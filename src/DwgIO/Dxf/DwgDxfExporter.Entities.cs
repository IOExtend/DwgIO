using DwgIO.Model;

namespace DwgIO.Dxf;

public static partial class DwgDxfExporter
{
    private sealed partial class DrawingWriter
    {
        private void WriteEntities(Space space)
        {
            _viewports = 1; // Reserve ID 1 even when the sheet's overall viewport is missing.
            var overall = space.SheetViewport;
            if (overall is not null)
            {
                Emit(overall);
            }
            foreach (var entity in space.Entities)
            {
                if (entity != overall)
                {
                    Emit(entity);
                }
            }

            if (space != _activePaperSpace)
            {
                return;
            }

            foreach (var entity in _orphans)
            {
                Skip(entity, DwgDxfSkipReason.MissingReference, "The block or block reference that contains it is not in the drawing.");
            }

            void Emit(DwgEntity entity)
            {
                if (Capture(space, entity, () => WriteEntity(space, entity)) is { } text)
                {
                    _dxf.Raw(text);
                    CountWritten(entity);
                    CountPolylineChildren(entity);
                }
            }
        }

        private void CountPolylineChildren(DwgEntity entity)
        {
            var children = entity.Kind switch
            {
                DwgEntityKind.Polyline when entity.TypeCode == 0x0F => entity.Polyline2dChildHandles ?? entity.AssembledChildHandles,
                DwgEntityKind.Polyline3d => entity.Polyline3dChildHandles ?? entity.AssembledChildHandles,
                DwgEntityKind.PolyfaceMesh or DwgEntityKind.PolygonMesh => entity.AssembledChildHandles,
                _ => null,
            };
            foreach (ulong handle in children ?? [])
            {
                if (SequenceChild(entity, handle) is { Kind: DwgEntityKind.Vertex or DwgEntityKind.SeqEnd })
                {
                    _mergedChildren.Add(handle);
                }
            }
        }

        private DwgEntity? SequenceChild(DwgEntity parent, ulong handle) =>
            _entitiesByHandle.TryGetValue(handle, out var child) && (child.OwnerHandle is null || child.OwnerHandle == parent.Handle)
                ? child
                : null;

        private void CountWritten(DwgEntity entity)
        {
            _writtenByType[entity.TypeName] = _writtenByType.GetValueOrDefault(entity.TypeName) + 1;
            if (entity.Handle != 0)
            {
                _written.Add(entity.Handle);
            }
        }

        /// <summary>
        /// Runs <paramref name="write"/> apart from the output, so that an entity which turns out not to be writable leaves
        /// nothing behind. Returns null and notes the reason in that case.
        /// </summary>
        private string? Capture(Space space, DwgEntity entity, Action write)
        {
            var (output, placement) = (_dxf.Output, _dxf.Placement);
            // The first pass only checks entities and assigns handles. Nested captures
            // (such as INSERT attributes) need the same success/skip result, not their text.
            using var buffer = ReferenceEquals(output, TextWriter.Null) ? null : new StringWriter { NewLine = "\r\n" };
            _dxf.Output = buffer ?? output;
            _dxf.Placement = new EntityPlacement(space.Record, space.Kind == DwgSpace.Paper, LinetypeNameOf(entity),
                _reactors.GetValueOrDefault(entity));
            _dxf.ReservedHandle = _entityHandles[entity];
            try
            {
                // Here rather than in WriteEntity, so that nested captures such as INSERT attributes are checked too.
                RequireKnownLayer(entity);
                write();
                return buffer?.ToString() ?? string.Empty;
            }
            catch (DxfSkipException ex)
            {
                Skip(entity, ex.Reason, ex.Message);
                return null;
            }
            finally
            {
                _dxf.ReservedHandle = null;
                (_dxf.Output, _dxf.Placement) = (output, placement);
            }
        }

        private static DxfSkipException Invalid(string detail) => new(DwgDxfSkipReason.InvalidData, detail);

        private static T Require<T>(T? value, string what)
            where T : class => value ?? throw Invalid($"The entity has no decoded {what}.");

        private void RequireKnownLayer(DwgEntity entity)
        {
            if (entity.LayerUnread)
            {
                throw new DxfSkipException(DwgDxfSkipReason.DecodingFailed,
                    "The layer reference was not read, so the entity is not written on a guessed layer.");
            }
            if (_document.Version.Year < 2000
                && (entity.TypeCode == 0x0F || entity.Kind is DwgEntityKind.Line or DwgEntityKind.Arc or DwgEntityKind.Circle
                    or DwgEntityKind.Point or DwgEntityKind.Solid or DwgEntityKind.Face3d or DwgEntityKind.Text
                    or DwgEntityKind.Attrib or DwgEntityKind.AttDef or DwgEntityKind.Insert)
                && entity.LayerHandle is ulong layer && layer != 0 && !_layersByHandle.ContainsKey(layer))
            {
                throw new DxfSkipException(DwgDxfSkipReason.MissingReference,
                    "The referenced layer is not in the drawing, so the entity is not written on a guessed layer.");
            }
        }

        private void WriteEntity(Space space, DwgEntity entity)
        {
            switch (entity.Kind)
            {
                case DwgEntityKind.Line or DwgEntityKind.Point or DwgEntityKind.Circle or DwgEntityKind.Arc or DwgEntityKind.Ellipse
                    or DwgEntityKind.Ray or DwgEntityKind.XLine or DwgEntityKind.Face3d or DwgEntityKind.Solid:
                    WriteShared(entity);
                    break;
                case DwgEntityKind.Polyline when entity.TypeCode == 0x0F:
                    WriteLegacyPolyline(entity);
                    break;
                case DwgEntityKind.Polyline:
                    WriteShared(entity);
                    break;
                case DwgEntityKind.Polyline3d when entity.IsPolyline3dFitted:
                    throw new DxfSkipException(DwgDxfSkipReason.UnsupportedVariant, "Curve-fit and spline-fit 3D polylines are not written.");
                case DwgEntityKind.Polyline3d:
                    WriteShared(entity);
                    break;
                case DwgEntityKind.PolyfaceMesh:
                    WritePolyfaceMesh(entity, Require(entity.PolyfaceMesh, "mesh"));
                    break;
                case DwgEntityKind.PolygonMesh:
                    WritePolygonMesh(entity, Require(entity.PolygonMesh, "mesh"));
                    break;
                case DwgEntityKind.Spline:
                    WriteSplineDefinition(entity, Require(entity.Spline, "curve"));
                    break;
                case DwgEntityKind.Text:
                    WriteTextEntity(entity);
                    break;
                case DwgEntityKind.AttDef:
                    WriteAttribute(entity, insert: null);
                    break;
                case DwgEntityKind.MText:
                    WriteMText(entity);
                    break;
                case DwgEntityKind.Insert:
                    WriteInsert(space, entity, Require(entity.Insert, "placement"));
                    break;
                case DwgEntityKind.Dimension:
                    WriteDimension(entity, Require(entity.Dimension, "dimension data"));
                    break;
                case DwgEntityKind.Leader:
                    WriteLeader(entity, Require(entity.Leader, "path"));
                    break;
                case DwgEntityKind.MultiLeader:
                    WriteMultiLeader(entity, Require(entity.MultiLeader, "leader data"));
                    break;
                case DwgEntityKind.Hatch:
                    WriteHatch(entity, Require(entity.Hatch, "boundary"));
                    break;
                case DwgEntityKind.Viewport:
                    WriteViewport(space, entity, Require(entity.Viewport, "view"), entity == space.SheetViewport);
                    break;
                default:
                    throw new DxfSkipException(DwgDxfSkipReason.NotDecoded, "This entity type is not decoded.");
            }
        }

        private void Begin(DwgEntity entity, string type, params ReadOnlySpan<string> subclasses)
        {
            BeginModelEntity(_dxf, entity, LayerNameOf(entity), _dxf.NewHandle(), type);
            foreach (string subclass in subclasses)
            {
                _dxf.Pair(100, subclass);
            }
        }

        private void Normal(DwgPoint3D? normal)
        {
            if (normal is not { } stored)
            {
                return;
            }

            if (!IsUsableNormal(normal))
            {
                throw Invalid("The extrusion direction is not usable.");
            }

            if (stored != new DwgPoint3D(0, 0, 1))
            {
                WriteUnitDirection(_dxf, 210, stored.X, stored.Y, stored.Z);
            }
        }

        private static (double X, double Y, double Z) PlacementNormal(DwgPoint3D stored)
        {
            if (!IsUsableNormal(stored))
            {
                throw Invalid("The extrusion direction is not usable.");
            }

            var unit = UnitDirection(stored.X, stored.Y, stored.Z);
            // These writers keep the entire OCS definition (not just its anchor). Do not tilt
            // it or let a reader choose a different local X axis for that unchanged definition.
            if (Math.Abs(MaxComponent(unit.X, unit.Y, 0) - OcsAxisCutoff) <= OcsAxisNudge)
            {
                bool worldY = UsesWorldYAxis(unit.X, unit.Y);
                if (!HasConsistentOcsAxis(unit.X, unit.Y, unit.Z, worldY)
                    || !NormalizesToOcsAxisInEveryOrder(stored.X, stored.Y, stored.Z, worldY))
                {
                    throw Invalid("The extrusion does not give a stable object-coordinate basis.");
                }
            }

            return unit;
        }

        /// <summary>
        /// Whether a point in the object coordinates of <paramref name="normal"/>, and everything within
        /// <paramref name="reach"/> of it, stays finite there and in the world.
        /// </summary>
        private static bool HasSafeWorldPlacement((double X, double Y, double Z) normal, double x, double y, double z,
            double reach = 0)
        {
            // Only coordinates near the largest numbers can overflow.
            if (MaxComponent(x, y, z) <= double.MaxValue / 4 && reach <= double.MaxValue / 8)
            {
                return true;
            }

            var readback = RenormalizeDirection(normal.X, normal.Y, normal.Z);
            var xAxis = OcsXAxis(readback.X, readback.Y, readback.Z);
            var yAxis = OcsYAxis(readback, xAxis);
            return Math.Abs(x) + reach <= WorldLimit && Math.Abs(y) + reach <= WorldLimit
                && HasSafeWorldComponent(x * xAxis.X, y * yAxis.X, z * readback.X, reach)
                && HasSafeWorldComponent(x * xAxis.Y, y * yAxis.Y, z * readback.Y, reach)
                && HasSafeWorldComponent(x * xAxis.Z, y * yAxis.Z, z * readback.Z, reach);
        }

        /// <summary>The entities that the partial export writes too, with its checks.</summary>
        private void WriteShared(DwgEntity source)
        {
            var entity = source;
            if (entity is { Kind: DwgEntityKind.Ellipse, Geometry: { Length: >= 12 } ellipse })
            {
                double start = ellipse[7], end = ellipse[8];
                if (Math.Abs(start) > Math.Tau || Math.Abs(end) > Math.Tau)
                {
                    double sweep = end - start;
                    double offset = Math.Round(sweep / Math.Tau) * Math.Tau;
                    // Reducing each end of a pair rounded whole turns apart can separate the phases of a whole
                    // ellipse. Either end can be the rounded one. A difference rounded to Tau alone is not
                    // enough: it can still be a trim. So can equal sums when one end is so large that they
                    // round a real gap away, which then shows between the reduced ends.
                    double gap = Math.Abs(Math.IEEERemainder(end % Math.Tau - start % Math.Tau, Math.Tau));
                    bool whole = double.IsFinite(sweep)
                        && (sweep > Math.Tau || offset != 0 && gap < EllipseParameterTolerance
                            && (MatchesRoundedTurn(start, end, offset, gap) || MatchesRoundedTurn(end, start, -offset, gap)));
                    entity = whole
                        ? WithParameters(entity, ellipse, 0, Math.Tau)
                        : WithParameters(entity, ellipse, start % Math.Tau, end % Math.Tau);
                }
            }

            int parts = IsValidGeometry(entity, out string? text)
                ? DwgDxfExporter.WriteEntity(_dxf, entity, LayerNameOf(entity), text)
                : 0;
            if (parts == 0)
            {
                throw Invalid("The geometry is incomplete, degenerate or outside the range that DXF readers can restore.");
            }

            if (parts > 1)
            {
                _split.Add(source);
            }
        }

        // Allow rounding the turn product, the resulting endpoint and the reduced phases, not a resolvable short trim.
        private static bool MatchesRoundedTurn(double from, double to, double offset, double gap) =>
            to == from + offset && gap <= (Ulp(offset) + Ulp(to)) * 0.5 + Ulp(Math.Tau);

        private static double Ulp(double value) => Math.BitIncrement(Math.Abs(value)) - Math.Abs(value);

        /// <summary>
        /// Drawings can store elliptical arcs that start or end after a whole turn. DXF readers expect parameters within
        /// one turn, so whole turns are dropped, which leaves the arc the same.
        /// </summary>
        private static DwgEntity WithParameters(DwgEntity source, double[] geometry, double start, double end) => new()
        {
            Handle = source.Handle,
            TypeCode = source.TypeCode,
            TypeName = source.TypeName,
            Kind = source.Kind,
            Geometry = [.. geometry[..7], start, end, .. geometry[9..]],
            LayerHandle = source.LayerHandle,
            LayerName = source.LayerName,
            IsInvisible = source.IsInvisible,
            ColorIndex = source.ColorIndex,
            TrueColorRgb = source.TrueColorRgb,
            Transparency = source.Transparency,
            LineWeight = source.LineWeight,
            LineTypeScale = source.LineTypeScale,
        };

        private void WriteLegacyPolyline(DwgEntity entity)
        {
            if (entity.Geometry is not { Length: >= 5 } geometry || (geometry.Length - 2) % 3 != 0)
            {
                throw Invalid("The vertices of the polyline are missing or incomplete.");
            }

            int count = (geometry.Length - 2) / 3;
            if (!IsUsableNormal(entity.PolylineExtrusion) || !geometry.All(double.IsFinite)
                || entity.Polyline2dVertexFlags is { } flags && flags.Count != count
                || entity.PolylineVertexWidths is { } widths && widths.Count != count
                || !TryPreparePolylineNormal(entity, out var normal))
            {
                throw Invalid("The polyline data is inconsistent or not finite.");
            }

            WritePolyline2d(_dxf, entity, LayerNameOf(entity), normal);
        }

        private void WritePolyfaceMesh(DwgEntity entity, DwgPolyfaceMeshData mesh)
        {
            // Faces refer to vertices with signed 16-bit numbers.
            if (mesh.Vertices.Count is 0 or > short.MaxValue || mesh.Faces.Count > short.MaxValue
                || mesh.Faces.Any(f => IsOutside(f.Vertex1) || IsOutside(f.Vertex2) || IsOutside(f.Vertex3) || IsOutside(f.Vertex4)))
            {
                throw Invalid("The mesh has no vertices, too many of them or faces with missing vertices.");
            }

            string layer = LayerNameOf(entity);
            ulong handle = BeginMesh(entity, "AcDbPolyFaceMesh");
            _dxf.Pair(70, 64);
            _dxf.Pair(71, mesh.Vertices.Count);
            _dxf.Pair(72, mesh.Faces.Count);
            var vertexRecords = SourceRecords(entity, 0x0D, mesh.Vertices.Count);
            for (int i = 0; i < mesh.Vertices.Count; i++)
            {
                BeginOwnedEntity(_dxf, "VERTEX", handle, layer, vertexRecords.ElementAtOrDefault(i)?.Transparency);
                _dxf.Pair(100, "AcDbVertex");
                _dxf.Pair(100, "AcDbPolyFaceMeshVertex");
                _dxf.Point(10, mesh.Vertices[i]);
                _dxf.Pair(70, 192);
            }

            var faceRecords = SourceRecords(entity, 0x0E, mesh.Faces.Count);
            for (int i = 0; i < mesh.Faces.Count; i++)
            {
                var face = mesh.Faces[i];
                BeginOwnedEntity(_dxf, "VERTEX", handle, layer, faceRecords.ElementAtOrDefault(i)?.Transparency);
                _dxf.Pair(100, "AcDbFaceRecord");
                _dxf.Vector(10, 0, 0, 0);
                _dxf.Pair(70, 128);
                _dxf.Pair(71, face.Vertex1);
                _dxf.Pair(72, face.Vertex2);
                _dxf.Pair(73, face.Vertex3);
                _dxf.Pair(74, face.Vertex4);
            }

            BeginOwnedEntity(_dxf, "SEQEND", handle, layer);

            bool IsOutside(short index) => Math.Abs((int)index) > mesh.Vertices.Count;
        }

        private void WritePolygonMesh(DwgEntity entity, DwgPolygonMeshData mesh)
        {
            if (mesh.Vertices.Count == 0 || mesh.VertexFlags.Count != mesh.Vertices.Count)
            {
                throw Invalid("The mesh has no complete vertices.");
            }

            string layer = LayerNameOf(entity);
            ulong handle = BeginMesh(entity, "AcDbPolygonMesh");
            _dxf.Pair(70, 16 | mesh.Flags);
            _dxf.Pair(71, mesh.MVertexCount);
            _dxf.Pair(72, mesh.NVertexCount);
            _dxf.Pair(73, mesh.MDensity);
            _dxf.Pair(74, mesh.NDensity);
            _dxf.Pair(75, mesh.CurveType);
            var vertexRecords = SourceRecords(entity, 0x0C, mesh.Vertices.Count);
            for (int i = 0; i < mesh.Vertices.Count; i++)
            {
                BeginOwnedEntity(_dxf, "VERTEX", handle, layer, vertexRecords.ElementAtOrDefault(i)?.Transparency);
                _dxf.Pair(100, "AcDbVertex");
                _dxf.Pair(100, "AcDbPolygonMeshVertex");
                _dxf.Point(10, mesh.Vertices[i]);
                _dxf.Pair(70, 64 | mesh.VertexFlags[i]);
            }

            BeginOwnedEntity(_dxf, "SEQEND", handle, layer);
        }

        /// <summary>
        /// The source records of one type in the order of the child list of <paramref name="mesh"/>. Empty unless all
        /// <paramref name="count"/> of them are known, so that a value is never taken from a neighbouring record.
        /// </summary>
        private DwgEntity[] SourceRecords(DwgEntity mesh, ushort typeCode, int count)
        {
            var children = mesh.AssembledChildHandles ?? [];
            var records = children.Select((_, i) => SourceVertex(_dxf, mesh, children, i))
                .OfType<DwgEntity>().Where(record => record.TypeCode == typeCode).ToArray();
            return records.Length == count ? records : [];
        }

        private ulong BeginMesh(DwgEntity entity, string subclass)
        {
            Begin(entity, "POLYLINE", subclass);
            _dxf.Pair(66, 1);
            _dxf.Vector(10, 0, 0, 0);
            return _entityHandles[entity];
        }

        private void WriteSplineDefinition(DwgEntity entity, DwgSplineData spline)
        {
            var (knots, controls, fits) = (spline.Knots, spline.ControlPoints, spline.FitPoints);
            bool isControlled = controls.Count > 0;
            if (spline.Degree < 1 || Math.Max(knots.Count, fits.Count) > short.MaxValue
                || (isControlled ? controls.Count <= spline.Degree || knots.Count != controls.Count + spline.Degree + 1 : fits.Count < 2)
                || (isControlled && !(knots[spline.Degree] < knots[controls.Count]))
                || (spline.Weights is { } weights && weights.Count != controls.Count)
                || knots.Zip(knots.Skip(1)).Any(pair => !(pair.First <= pair.Second)))
            {
                throw Invalid("The curve definition is incomplete or inconsistent.");
            }

            bool isRational = isControlled && (spline.IsRational || spline.Weights?.Any(w => w != 1) == true);
            Begin(entity, "SPLINE", "AcDbSpline");
            _dxf.Pair(70, (spline.IsClosed ? 1 : 0) | (spline.IsPeriodic ? 2 : 0) | (isRational ? 4 : 0));
            _dxf.Pair(71, spline.Degree);
            _dxf.Pair(72, knots.Count);
            _dxf.Pair(73, controls.Count);
            _dxf.Pair(74, fits.Count);
            if (isControlled)
            {
                _dxf.Pair(42, spline.KnotTolerance ?? 1e-7);
                _dxf.Pair(43, spline.ControlTolerance ?? 1e-7);
            }
            else
            {
                _dxf.Pair(44, spline.FitTolerance ?? 1e-10);
                WriteTangent(12, spline.StartTangent);
                WriteTangent(13, spline.EndTangent);
            }

            foreach (double knot in knots)
            {
                _dxf.Pair(40, knot);
            }

            if (isRational)
            {
                for (int i = 0; i < controls.Count; i++)
                {
                    _dxf.Pair(41, spline.Weights?[i] ?? 1.0);
                }
            }

            foreach (var point in controls)
            {
                _dxf.Point(10, point);
            }

            foreach (var point in fits)
            {
                _dxf.Point(11, point);
            }

            // A zero vector means that the drawing does not fix the direction.
            void WriteTangent(int code, DwgPoint3D? tangent)
            {
                if (tangent is { } direction && direction != default)
                {
                    _dxf.Point(code, direction);
                }
            }
        }

        private void WriteInsert(Space space, DwgEntity entity, DwgInsertData insert)
        {
            if (ShownBlock(entity) is not { Kind: DwgSpace.BlockDefinition } block)
            {
                throw new DxfSkipException(DwgDxfSkipReason.MissingReference, "The referenced block is not in the drawing.");
            }

            if (_recursive.Contains(entity))
            {
                throw Invalid("The reference would make a block contain itself.");
            }

            // A block reference requires nonzero scale factors. Do not replace a
            // corrupt stored factor with a guessed scale.
            if (IsZeroScale(insert.Scale))
            {
                throw Invalid("The block reference has a zero scale factor.");
            }

            // DXF groups 70 and 71 must hold positive signed 16-bit counts.
            if (HasInvalidArrayCounts(entity, insert))
            {
                throw Invalid("The block array row or column count is outside 1 through 32767.");
            }

            var normal = PlacementNormal(insert.Extrusion);
            var anchor = insert.InsertionPoint;
            if (!HasSafeWorldPlacement(normal, anchor.X, anchor.Y, anchor.Z))
            {
                throw Invalid("The insertion point has no finite place in the world.");
            }

            ulong handle = _entityHandles[entity];
            string layer = LayerNameOf(entity);
            var attributes = new List<(DwgEntity Entity, string Text)>();
            foreach (var attribute in _attributes.GetValueOrDefault(entity.Handle, []))
            {
                if (Capture(space, attribute, () => WriteAttribute(attribute, handle)) is { } text)
                {
                    attributes.Add((attribute, text));
                }
            }

            _dxf.ReservedHandle = handle; // the attributes have used it up
            bool isArray = entity.TypeCode == 0x08;
            Begin(entity, "INSERT", isArray ? "AcDbMInsertBlock" : "AcDbBlockReference");
            if (attributes.Count > 0)
            {
                _dxf.Pair(66, 1);
            }

            _dxf.Pair(2, block.Name);
            _dxf.Point(10, insert.InsertionPoint);
            _dxf.Pair(41, insert.Scale.X);
            _dxf.Pair(42, insert.Scale.Y);
            _dxf.Pair(43, insert.Scale.Z);
            _dxf.Angle(50, insert.Rotation);
            if (isArray)
            {
                _dxf.Pair(70, insert.ColumnCount);
                _dxf.Pair(71, insert.RowCount);
                _dxf.Pair(44, insert.ColumnSpacing);
                _dxf.Pair(45, insert.RowSpacing);
            }

            if (insert.Extrusion != new DwgPoint3D(0, 0, 1))
            {
                _dxf.Vector(210, normal.X, normal.Y, normal.Z);
            }
            if (attributes.Count == 0)
            {
                return;
            }

            foreach (var (attribute, text) in attributes)
            {
                _dxf.Raw(text);
                CountWritten(attribute);
            }

            BeginOwnedEntity(_dxf, "SEQEND", handle, layer);
            if (entity.SeqEndHandle is ulong terminatorHandle && SequenceChild(entity, terminatorHandle) is { Kind: DwgEntityKind.SeqEnd })
            {
                _mergedChildren.Add(terminatorHandle);
            }
        }

        private void WriteViewport(Space space, DwgEntity entity, DwgViewportData view, bool isOverall)
        {
            bool hasView = view.ViewHeight > 0 && double.IsFinite(view.ViewHeight);
            Begin(entity, "VIEWPORT", "AcDbViewport");
            _dxf.Point(10, view.Center);
            _dxf.Pair(40, view.Width);
            _dxf.Pair(41, view.Height);
            int number = isOverall ? 1 : ++_viewports;
            _dxf.Pair(68, (view.StatusFlags & 0x20000) != 0 ? 0 : number);
            _dxf.Pair(69, number);
            _dxf.Point(12, view.ViewCenter);
            _dxf.Point(13, new DwgPoint2D(0, 0));
            _dxf.Point(14, new DwgPoint2D(10, 10));
            _dxf.Point(15, new DwgPoint2D(10, 10));
            _dxf.Point(16, view.ViewDirection == default ? new DwgPoint3D(0, 0, 1) : view.ViewDirection);
            _dxf.Point(17, view.ViewTarget);
            _dxf.Pair(42, view.LensLength > 0 ? view.LensLength : 50.0);
            _dxf.Pair(43, 0.0);
            _dxf.Pair(44, 0.0);
            _dxf.Pair(45, hasView ? view.ViewHeight : Math.Max(view.Height, 1));
            _dxf.Pair(50, 0.0);
            _dxf.Angle(51, view.TwistAngleRadians);
            _dxf.Pair(72, 100);
            foreach (ulong frozen in view.FrozenLayerHandles)
            {
                if (_layers.Find(l => l.Layer.Handle == frozen && frozen != 0) is { Handle: not 0 } layer)
                {
                    _dxf.Handle(331, layer.Handle);
                }
            }

            // A viewport and its clip boundary must be owned by the same paper-space block.
            ulong? clipHandle = view.HasNonRectangularClip && space.Kind == DwgSpace.Paper
                && view.ClipBoundaryHandle is ulong sourceHandle
                && _entitiesByHandle.TryGetValue(sourceHandle, out var boundary)
                && space.Contains(boundary)
                ? WrittenHandle(sourceHandle) : null;
            bool isClipped = clipHandle.HasValue;
            _dxf.Pair(90, (int)(isClipped ? view.StatusFlags : view.StatusFlags & ~0x10000u));
            if (isClipped)
            {
                _dxf.Handle(340, clipHandle!.Value);
            }

            _dxf.Pair(1, "");
            _dxf.Pair(281, 0);
            _dxf.Pair(71, 0);
            _dxf.Pair(74, 0);
            _dxf.Vector(110, 0, 0, 0);
            _dxf.Vector(111, 1, 0, 0);
            _dxf.Vector(112, 0, 1, 0);
            _dxf.Pair(79, 0);
            _dxf.Pair(146, 0.0);
        }

        /// <summary>The handle in the file of an entity of the drawing, or null when it is not written.</summary>
        private ulong? WrittenHandle(ulong? source) =>
            source is ulong handle && _written.Contains(handle) && _entitiesByHandle.TryGetValue(handle, out var entity)
                ? _entityHandles[entity]
                : null;
    }
}

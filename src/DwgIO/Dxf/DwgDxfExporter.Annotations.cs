using System.Text;
using DwgIO.Model;

namespace DwgIO.Dxf;

public static partial class DwgDxfExporter
{
    private sealed partial class DrawingWriter
    {
        private void WriteTextEntity(DwgEntity entity)
        {
            if (!IsValidGeometry(entity, out string? text))
            {
                throw Invalid("The text content or placement cannot be safely represented in DXF.");
            }

            text = EscapeLine(text!);
            Begin(entity, "TEXT", "AcDbText");
            WriteTextGroups(_dxf, entity, entity.Geometry!, text, StyleOf(entity.TextStyleHandle).Name);
        }

        /// <summary>Applies the option for supplementary characters to a text whose caret pairs are in place.</summary>
        private string EscapeLine(string encoded)
        {
            if (_escapeSupplementaryCharacters)
            {
                encoded = EncodeControls(encoded, encodeCaret: false, escapeSupplementaryCharacters: true, controlsAlreadyEncoded: true);
            }
            return Utf8.GetByteCount(encoded) <= TextGroupByteLimit
                ? encoded
                : throw Invalid("The text is longer than a DXF string can be.");
        }

        /// <summary>Writes an ATTDEF or an ATTRIB of <paramref name="insert"/>.</summary>
        private void WriteAttribute(DwgEntity entity, ulong? insert)
        {
            if (entity.Geometry is not { Length: >= 9 } geometry || entity.TextPlacement is not { } placement
                || !(geometry[3] > 0) || entity.Attrib is not { } attribute)
            {
                throw Invalid("The text has no complete placement or no height.");
            }

            string type = entity.Kind == DwgEntityKind.Attrib ? "ATTRIB" : "ATTDEF";

            // PlainText already interpreted the multiline formatting, including escaped literal backslashes.
            string text = attribute.HasMTextValue ? EscapePercentRuns((entity.PlainText ?? "").ReplaceLineEndings(" ")) : entity.Text ?? "";
            geometry = [.. geometry];
            geometry[5] = geometry[5] > 0 ? geometry[5] : 1.0;
            placement = placement with { GenerationFlags = placement.GenerationFlags & 6 };
            if (!geometry.All(double.IsFinite) || !IsValidTextLine(text, placement, geometry, entity.TextExtrusion, out string? encoded,
                decodeEscapes: !attribute.HasMTextValue))
            {
                throw Invalid("The text content or placement cannot be safely represented in DXF.");
            }

            encoded = EscapeLine(encoded!);
            var parent = _dxf.Placement!;
            _dxf.Placement = parent with { Owner = insert ?? parent.Owner };
            Begin(entity, type, "AcDbText");
            WriteTextLine(_dxf, placement, geometry, entity.TextExtrusion, encoded, StyleOf(entity.TextStyleHandle).Name);
            _dxf.Pair(100, type == "ATTRIB" ? "AcDbAttribute" : "AcDbAttributeDefinition");
            if (type == "ATTDEF")
            {
                _dxf.Text(3, attribute.Prompt ?? "");
            }

            _dxf.Text(2, attribute.Tag);
            _dxf.Pair(70, attribute.Flags & 0xF);
            _dxf.Pair(74, (int)geometry[8]);
        }

        // Readers can consume %% even without a recognized suffix. Write each sign in a run as %%%.
        private static string EscapePercentRuns(string text) =>
            System.Text.RegularExpressions.Regex.Replace(text, "%{2,}",
                run => run.Value.Replace("%", "%%%", StringComparison.Ordinal));

        private void WriteMText(DwgEntity entity)
        {
            if (entity.Geometry is not { Length: >= 7 } geometry || !(geometry[3] > 0))
            {
                throw Invalid("The text has no complete placement or no height.");
            }

            Begin(entity, "MTEXT", "AcDbMText");
            _dxf.Vector(10, geometry[0], geometry[1], geometry[2]);
            _dxf.Pair(40, geometry[3]);
            _dxf.Pair(41, Math.Max(0, geometry[5]));
            _dxf.Pair(71, geometry[6] is >= 1 and <= 9 ? (int)geometry[6] : 1);
            _dxf.Pair(72, entity.MTextLayout is { DrawingDirection: 1 or 3 or 5 } layout ? (int)layout.DrawingDirection : 5);
            WriteMTextChunks(_dxf, EncodeMText(entity.Text ?? ""));
            _dxf.Pair(7, StyleOf(entity.TextStyleHandle).Name);
            Normal(entity.MTextExtrusion);
            var direction = MTextBaseline(entity, geometry);
            if (!IsUsableNormal(direction))
            {
                throw Invalid("The text direction is not usable.");
            }

            WriteUnitDirection(_dxf, 11, direction.X, direction.Y, direction.Z);
            if (entity.MTextLayout is { LineSpacingStyle: 1 or 2, LineSpacingFactor: >= 0.25 and <= 4 } spacing)
            {
                _dxf.Pair(73, (int)spacing.LineSpacingStyle);
                _dxf.Pair(44, spacing.LineSpacingFactor);
            }
        }

        /// <summary>Writes genuine DWG Unicode escapes as UTF-8 without interpreting the MTEXT formatting.
        /// The codes, carets included, are the same in DWG and DXF; only real control characters change.</summary>
        private string EncodeMText(string text)
        {
            StringBuilder? decoded = null;
            int copied = 0;
            for (int i = 0; i + 1 < text.Length; i++)
            {
                if (text[i] != '\\')
                {
                    continue;
                }

                if (text[i + 1] == '\\')
                {
                    i++;
                    continue;
                }

                if (!TryReadUnicodeEscape(text, i, out char first, out int last))
                {
                    continue;
                }

                decoded ??= new StringBuilder(text.Length);
                decoded.Append(text.AsSpan(copied, i - copied));
                if (char.IsHighSurrogate(first) && TryReadUnicodeEscape(text, last + 1, out char second, out int pairEnd)
                    && char.IsLowSurrogate(second))
                {
                    decoded.Append(first).Append(second);
                    last = pairEnd;
                }
                else if (first >= '\u00A0' && !char.IsSurrogate(first))
                {
                    decoded.Append(first);
                }
                else
                {
                    // ASCII escapes can introduce commands, format arguments or percent tokens after substitution.
                    throw new DxfSkipException(DwgDxfSkipReason.UnsupportedVariant, "The MTEXT Unicode escape cannot safely be written as literal text.");
                }

                i = last;
                copied = last + 1;
            }

            return EncodeControls(decoded?.Append(text.AsSpan(copied)).ToString() ?? text, encodeCaret: false, _escapeSupplementaryCharacters);
        }

        private void WriteDimension(DwgEntity entity, DwgDimensionData dimension)
        {
            var (kind, subclass) = entity.TypeCode switch
            {
                0x14 => (6, "AcDbOrdinateDimension"),
                0x15 => (0, "AcDbAlignedDimension"),
                0x16 => (1, "AcDbAlignedDimension"),
                0x17 => (5, "AcDb3PointAngularDimension"),
                0x18 => (2, "AcDb2LineAngularDimension"),
                0x19 => (4, "AcDbRadialDimension"),
                0x1A => (3, "AcDbDiametricDimension"),
                _ => (5, "AcDbArcDimension"),
            };
            bool isArcLength = entity.TypeCode >= 500;
            if (_recursive.Contains(entity))
            {
                throw Invalid("The dimension would make a block contain itself.");
            }

            Begin(entity, isArcLength ? "ARC_DIMENSION" : "DIMENSION", "AcDbDimension");
            // Without its block a reader draws the dimension from the values below.
            if (ShownBlock(entity) is { } block)
            {
                _dxf.Pair(2, block.Name);
            }

            _dxf.Point(10, dimension.DefinitionPoint);
            _dxf.Vector(11, dimension.TextMidPoint.X, dimension.TextMidPoint.Y, dimension.Elevation);
            if (dimension.BlockInsertionPoint != default)
            {
                _dxf.Vector(12, dimension.BlockInsertionPoint.X, dimension.BlockInsertionPoint.Y, dimension.Elevation);
            }

            // Bit 0 of the stored flags is the opposite of 128 (text at a user position), bit 1 is 32 (own block).
            _dxf.Pair(70, kind | ((dimension.Flags & 2) != 0 ? 32 : 0) | (dimension.IsOrdinateX == true ? 64 : 0)
                | ((dimension.Flags & 1) == 0 ? 128 : 0));
            _dxf.Text(1, dimension.UserText);
            _dxf.Pair(71, dimension.AttachmentPoint is >= 1 and <= 9 ? dimension.AttachmentPoint : 5);
            _dxf.Pair(72, dimension.LineSpacingStyle is 1 or 2 ? dimension.LineSpacingStyle : 1);
            _dxf.Pair(41, dimension.LineSpacingFactor is >= 0.25 and <= 4 ? dimension.LineSpacingFactor : 1.0);
            _dxf.Pair(42, dimension.ActualMeasurement);
            if (dimension.TextRotationRadians != 0)
            {
                _dxf.Angle(53, dimension.TextRotationRadians);
            }

            if (dimension.HorizontalDirectionRadians != 0)
            {
                _dxf.Angle(51, dimension.HorizontalDirectionRadians);
            }

            if (dimension.FlipArrow1 == true)
            {
                _dxf.Pair(74, 1);
            }

            if (dimension.FlipArrow2 == true)
            {
                _dxf.Pair(75, 1);
            }

            Normal(dimension.Extrusion);
            _dxf.Pair(3, Standard);
            // The oblique angle goes with the common dimension groups: the DXF reader of Autodesk Navisworks does not
            // open a file that has it in the subclass of the aligned or rotated dimension.
            if (entity.TypeCode is 0x15 or 0x16 && dimension.ExtensionLineAngleRadians is { } oblique && oblique != 0)
            {
                _dxf.Angle(52, oblique);
            }

            _dxf.Pair(100, subclass);
            if (dimension.CurvePoint is { } curvePoint)
            {
                _dxf.Point(15, curvePoint);
                _dxf.Pair(40, dimension.LeaderLength ?? 0);
                return;
            }

            WritePoint(13, dimension.XLine1Point);
            WritePoint(14, dimension.XLine2Point);
            WritePoint(15, dimension.VertexPoint ?? dimension.SecondLineStartPoint);
            if (dimension.DimensionArcPoint is { } arc)
            {
                _dxf.Vector(16, arc.X, arc.Y, dimension.Elevation);
            }

            if (entity.TypeCode is 0x15 or 0x16)
            {
                if (dimension.RotationRadians is { } rotation)
                {
                    _dxf.Angle(50, rotation);
                }

                if (entity.TypeCode == 0x15)
                {
                    _dxf.Pair(100, "AcDbRotatedDimension");
                }
            }

            if (isArcLength)
            {
                _dxf.Flag(70, dimension.IsPartialArc == true);
                _dxf.Pair(40, dimension.ArcStartAngleRadians ?? 0);
                _dxf.Pair(41, dimension.ArcEndAngleRadians ?? 0);
                _dxf.Flag(71, dimension.HasArcLeader == true);
                WritePoint(16, dimension.ArcLeaderPoint1);
                WritePoint(17, dimension.ArcLeaderPoint2);
            }

            void WritePoint(int code, DwgPoint3D? point)
            {
                if (point is { } value)
                {
                    _dxf.Point(code, value);
                }
            }
        }

        private void WriteLeader(DwgEntity entity, DwgLeaderData leader)
        {
            if (leader.Points.Count < 2)
            {
                throw Invalid("The leader has fewer than two points.");
            }

            ulong? annotation = WrittenHandle(leader.AnnotationHandle);
            Begin(entity, "LEADER", "AcDbLeader");
            _dxf.Pair(3, Standard);
            _dxf.Flag(71, leader.HasArrowhead ?? true);
            _dxf.Pair(72, leader.PathType);
            _dxf.Pair(73, annotation is null ? 3 : leader.AnnotationType);
            _dxf.Flag(74, leader.IsHookLineOnXDirection == true);
            _dxf.Pair(75, 0);
            if (leader is { TextBoxHeight: { } height, TextBoxWidth: { } width })
            {
                _dxf.Pair(40, height);
                _dxf.Pair(41, width);
            }

            _dxf.Pair(76, leader.Points.Count);
            foreach (var point in leader.Points)
            {
                _dxf.Point(10, point);
            }

            if (annotation is ulong target)
            {
                _dxf.Handle(340, target);
            }

            _dxf.Point(211, leader.XDirection ?? new DwgPoint3D(1, 0, 0));
            Normal(leader.Extrusion);
            _dxf.Point(212, leader.BlockOffset ?? default);
            _dxf.Point(213, leader.AnnotationOffset ?? default);
        }

        private void WriteMultiLeader(DwgEntity entity, DwgMultiLeaderData leader)
        {
            var block = ShownBlock(entity);
            if (leader.Block is not null && block is null)
            {
                throw new DxfSkipException(DwgDxfSkipReason.MissingReference, "The block it shows is not in the drawing.");
            }

            if (_recursive.Contains(entity))
            {
                throw Invalid("The leader would make a block contain itself.");
            }

            Begin(entity, "MULTILEADER", "AcDbMLeader");
            WriteMultiLeaderContext(leader, block);
            _dxf.Handle(340, _multiLeaderStyle);
            _dxf.Pair(90, unchecked((int)leader.OverrideFlags));
            _dxf.Pair(170, leader.LeaderType);
            Color(91, leader.LineColor);
            _dxf.Handle(341, LinetypeHandle(leader.LinetypeHandle));
            _dxf.Pair(171, leader.LineWeight);
            _dxf.Flag(290, leader.HasLanding);
            _dxf.Flag(291, leader.HasDogleg);
            _dxf.Pair(41, leader.LandingDistance);
            if (Find(leader.ArrowheadHandle) is { } arrowhead)
            {
                _dxf.Handle(342, arrowhead.Record);
            }

            _dxf.Pair(42, leader.ArrowheadSize);
            _dxf.Pair(172, leader.ContentType);
            _dxf.Handle(343, StyleOf(leader.TextStyleHandle).Handle);
            _dxf.Pair(173, leader.LeftAttachment);
            _dxf.Pair(95, leader.RightAttachment);
            _dxf.Pair(174, leader.TextAngleType);
            _dxf.Pair(175, leader.TextAlignmentType);
            Color(92, leader.TextColor);
            _dxf.Flag(292, leader.HasTextFrame);
            if (block is not null)
            {
                _dxf.Handle(344, block.Record);
            }

            Color(93, leader.BlockColor);
            _dxf.Point(10, leader.BlockScale);
            _dxf.Pair(43, leader.BlockRotationRadians);
            _dxf.Pair(176, leader.BlockConnectionType);
            _dxf.Flag(293, leader.IsAnnotative);
            if (leader.Arrowheads is { } arrows)
            {
                for (int index = 0; index < arrows.Count; index++)
                {
                    if (!arrows[index].IsDefault && Find(arrows[index].ArrowheadHandle) is { Kind: DwgSpace.BlockDefinition } custom)
                    {
                        _dxf.Pair(94, index);
                        _dxf.Handle(345, custom.Record);
                    }
                }
            }

            foreach (var label in leader.BlockLabels)
            {
                if (WrittenHandle(label.AttributeDefinitionHandle) is ulong definition)
                {
                    _dxf.Handle(330, definition);
                    _dxf.Pair(177, label.Index);
                    _dxf.Pair(44, label.Width);
                    _dxf.Text(302, label.Text);
                }
            }

            _dxf.Flag(294, leader.IsTextDirectionNegative);
            _dxf.Pair(178, leader.TextEditorAlignment);
            _dxf.Pair(179, leader.TextAttachmentPoint);
            _dxf.Pair(45, leader.Scale);
        }

        private void WriteMultiLeaderContext(DwgMultiLeaderData leader, Space? block)
        {
            _dxf.Pair(300, "CONTEXT_DATA{");
            _dxf.Pair(40, leader.ContextScale);
            _dxf.Point(10, leader.ContentBasePoint);
            _dxf.Pair(41, leader.TextHeight);
            _dxf.Pair(140, leader.ContextArrowheadSize);
            _dxf.Pair(145, leader.LandingGap);
            _dxf.Pair(174, leader.ContextLeftAttachment);
            _dxf.Pair(175, leader.ContextRightAttachment);
            _dxf.Pair(176, leader.ContextTextAlignment);
            _dxf.Pair(177, leader.ContextBlockConnectionType);
            _dxf.Flag(290, leader.Text is not null);
            if (leader.Text is { } text)
            {
                string label = EncodeMText(text.Label);
                if (Utf8.GetByteCount(label) > TextGroupByteLimit)
                {
                    throw Invalid("The text is longer than a DXF string can be.");
                }

                _dxf.Pair(304, label);
                _dxf.Point(11, text.Normal);
                _dxf.Handle(340, StyleOf(text.StyleHandle).Handle);
                _dxf.Point(12, text.Location);
                _dxf.Point(13, text.Direction);
                _dxf.Pair(42, text.RotationRadians);
                _dxf.Pair(43, text.Width);
                _dxf.Pair(44, text.Height);
                _dxf.Pair(45, text.LineSpacingFactor);
                _dxf.Pair(170, text.LineSpacingStyle);
                Color(90, text.Color);
                _dxf.Pair(171, text.Alignment);
                _dxf.Pair(172, text.FlowDirection);
                Color(91, text.BackgroundColor);
                _dxf.Pair(141, text.BackgroundScale);
                _dxf.Pair(92, unchecked((int)text.BackgroundTransparency));
                _dxf.Flag(291, text.HasBackgroundFill);
                _dxf.Flag(292, text.HasBackgroundMask);
                _dxf.Pair(173, text.ColumnType);
                _dxf.Flag(293, text.IsHeightAutomatic);
                _dxf.Pair(142, text.ColumnWidth);
                _dxf.Pair(143, text.ColumnGutter);
                _dxf.Flag(294, text.IsColumnFlowReversed);
                foreach (double size in text.ColumnSizes)
                {
                    _dxf.Pair(144, size);
                }

                _dxf.Flag(295, text.HasWordBreak);
            }

            _dxf.Flag(296, leader.Block is not null);
            if (leader.Block is { } content && block is not null)
            {
                _dxf.Handle(341, block.Record);
                _dxf.Point(14, content.Normal);
                _dxf.Point(15, content.Location);
                _dxf.Point(16, content.Scale);
                _dxf.Pair(46, content.RotationRadians);
                Color(93, content.Color);
                foreach (double value in content.Transform)
                {
                    _dxf.Pair(47, value);
                }
            }

            _dxf.Point(110, leader.BasePoint);
            _dxf.Point(111, leader.BaseDirection);
            _dxf.Point(112, leader.BaseVertical);
            _dxf.Flag(297, leader.IsNormalReversed);
            foreach (var root in leader.Roots)
            {
                _dxf.Pair(302, "LEADER{");
                _dxf.Flag(290, root.IsContentValid);
                _dxf.Flag(291, true);
                _dxf.Point(10, root.ConnectionPoint);
                _dxf.Point(11, root.Direction);
                foreach (var gap in root.Breaks)
                {
                    _dxf.Point(12, gap.Start);
                    _dxf.Point(13, gap.End);
                }

                _dxf.Pair(90, root.LeaderIndex);
                _dxf.Pair(40, root.LandingDistance);
                foreach (var line in root.Lines)
                {
                    _dxf.Pair(304, "LEADER_LINE{");
                    foreach (var point in line.Points)
                    {
                        _dxf.Point(10, point);
                    }

                    foreach (var segment in line.Breaks)
                    {
                        _dxf.Pair(90, segment.SegmentIndex);
                        foreach (var gap in segment.Breaks)
                        {
                            _dxf.Point(11, gap.Start);
                            _dxf.Point(12, gap.End);
                        }
                    }

                    _dxf.Pair(91, line.LineIndex);
                    _dxf.Pair(305, "}");
                }

                _dxf.Pair(303, "}");
            }

            _dxf.Pair(301, "}");
        }

        // The packed value holds the colour method in its high byte, in DXF as in DWG.
        private void Color(int code, DwgStoredColor color) => _dxf.Pair(code, unchecked((int)color.PackedColor));

        private ulong LinetypeHandle(ulong? source)
        {
            string name = _linetypesByHandle.GetValueOrDefault(source ?? 0, BuiltInLinetype(ByLayer));
            return _linetypes.Find(l => l.Name == name).Handle;
        }

        /// <summary>
        /// Finds the hatches that can stay associative. A hatch refers to its boundary entities and each of them back to the
        /// hatch, so all of them have to be in the file, in the same block. Without that the hatch keeps its stored boundary.
        /// </summary>
        private void LinkHatches()
        {
            _associative.Clear();
            _reactors.Clear();
            foreach (var space in _blocks)
            {
                HashSet<DwgEntity>? members = null;
                foreach (var entity in space.Entities)
                {
                    if (entity is not { Kind: DwgEntityKind.Hatch, Hatch: { IsAssociative: true } hatch }
                        || WrittenHandle(entity.Handle) is not ulong handle)
                    {
                        continue;
                    }

                    members ??= new(space.Entities, ReferenceEqualityComparer.Instance);
                    var sources = hatch.Loops.SelectMany(l => l.BoundaryHandles ?? [0]).Distinct()
                        .Select(h => WrittenHandle(h) is null ? null : _entitiesByHandle[h]).ToList();
                    if (sources.Count == 0 || sources.Exists(s => s is null || s == entity || !members.Contains(s) || _split.Contains(s)))
                    {
                        continue;
                    }

                    _associative.Add(entity);
                    foreach (var source in sources)
                    {
                        if (!_reactors.TryGetValue(source!, out var hatches))
                        {
                            _reactors.Add(source!, hatches = []);
                        }

                        hatches.Add(handle);
                    }
                }
            }
        }

        private void WriteHatch(DwgEntity entity, DwgHatchData hatch)
        {
            bool isSolid = hatch.IsSolidFill || hatch.IsGradient;
            if (hatch.Loops.Count == 0 || (!isSolid && hatch.PatternLines is not { Count: > 0 }))
            {
                throw Invalid("The hatch has no boundary or no pattern lines.");
            }

            bool isAssociative = _associative.Contains(entity);
            Begin(entity, "HATCH", "AcDbHatch");
            _dxf.Vector(10, 0, 0, hatch.Elevation);
            var normal = PlacementNormal(hatch.Extrusion);
            _dxf.Vector(210, normal.X, normal.Y, normal.Z);
            _dxf.Text(2, isSolid || hatch.PatternName.Length == 0 ? "SOLID" : hatch.PatternName);
            _dxf.Flag(70, isSolid);
            _dxf.Flag(71, isAssociative);
            _dxf.Pair(91, hatch.Loops.Count);
            foreach (var loop in hatch.Loops)
            {
                WriteHatchLoop(loop);
                var sources = isAssociative ? loop.BoundaryHandles! : [];
                _dxf.Pair(97, sources.Count);
                foreach (ulong source in sources)
                {
                    _dxf.Handle(330, WrittenHandle(source)!.Value);
                }
            }

            _dxf.Pair(75, hatch.Style);
            _dxf.Pair(76, hatch.PatternType ?? 1);
            if (!isSolid)
            {
                WriteHatchPattern(hatch);
            }

            if (hatch.PixelSize is { } pixelSize)
            {
                _dxf.Pair(47, pixelSize);
            }

            var seeds = hatch.SeedPoints ?? [];
            _dxf.Pair(98, seeds.Count);
            foreach (var seed in seeds)
            {
                _dxf.Point(10, seed);
            }

            if (hatch is { IsGradient: true, Gradient: { } gradient })
            {
                WriteGradient(gradient);
            }
        }

        private void WriteHatchLoop(DwgHatchLoop loop)
        {
            if (loop.Vertices is { } vertices)
            {
                bool hasCurvedSegment = false;
                for (int i = 0; i < vertices.Count; i++)
                {
                    int next = i + 1 == vertices.Count ? 0 : i + 1;
                    if ((next != 0 || loop.IsClosed) && vertices[i].Bulge != 0
                        && (vertices[i].X != vertices[next].X || vertices[i].Y != vertices[next].Y))
                    {
                        hasCurvedSegment = true;
                        break;
                    }
                }

                // Two opposite bulges on the same chord retrace an arc, rather than bounding a lens.
                if (vertices.Count == 2 && loop.IsClosed && vertices[0].Bulge == -vertices[1].Bulge)
                {
                    hasCurvedSegment = false;
                }

                if (!hasCurvedSegment && !HasNoncollinearPoints(vertices.Select(v => new DwgPoint2D(v.X, v.Y))))
                {
                    throw Invalid("A polyline boundary path cannot enclose an area.");
                }

                _dxf.Pair(92, (int)(loop.Flags | 2));
                bool hasBulge = vertices.Any(v => v.Bulge != 0);
                _dxf.Flag(72, hasBulge);
                _dxf.Flag(73, loop.IsClosed);
                _dxf.Pair(93, vertices.Count);
                foreach (var vertex in vertices)
                {
                    _dxf.Point(10, new DwgPoint2D(vertex.X, vertex.Y));
                    if (hasBulge)
                    {
                        _dxf.Pair(42, vertex.Bulge);
                    }
                }

                return;
            }

            var edges = loop.Edges ?? throw Invalid("A boundary path has no stored edges.");
            if (edges.All(e => e is DwgHatchLineEdge)
                && !HasNoncollinearPoints(edges.Cast<DwgHatchLineEdge>().SelectMany(e => new[] { e.Start, e.End })))
            {
                throw Invalid("A straight boundary path cannot enclose an area.");
            }

            // An arc or ellipse that is nearly a whole turn takes two edges, so the angles come before the count.
            var sweeps = edges.Select(e => e switch
            {
                DwgHatchArcEdge arc => HatchArcSweeps(arc),
                DwgHatchEllipseEdge ellipse => HatchEllipseSweeps(ellipse.StartAngleRadians, ellipse.EndAngleRadians, ellipse.AxisRatio,
                    double.Hypot(ellipse.MajorAxisEndPoint.X, ellipse.MajorAxisEndPoint.Y), ellipse.IsCounterClockwise),
                _ => [default],
            }).ToList();
            _dxf.Pair(92, (int)(loop.Flags & ~2u));
            _dxf.Pair(93, sweeps.Sum(s => s.Length));
            foreach (var (edge, (start, end)) in edges.Zip(sweeps).SelectMany(e => e.Second.Select(s => (e.First, s))))
            {
                switch (edge)
                {
                    case DwgHatchLineEdge line:
                        _dxf.Pair(72, 1);
                        _dxf.Point(10, line.Start);
                        _dxf.Point(11, line.End);
                        break;
                    case DwgHatchArcEdge arc:
                        // DXF mirrors the angles of a clockwise edge in the same way as DWG.
                        _dxf.Pair(72, 2);
                        _dxf.Point(10, arc.Center);
                        _dxf.Pair(40, arc.Radius);
                        _dxf.Pair(50, start);
                        _dxf.Pair(51, end);
                        _dxf.Flag(73, arc.IsCounterClockwise);
                        break;
                    case DwgHatchEllipseEdge ellipse:
                        _dxf.Pair(72, 3);
                        _dxf.Point(10, ellipse.Center);
                        _dxf.Point(11, ellipse.MajorAxisEndPoint);
                        _dxf.Pair(40, ellipse.AxisRatio);
                        _dxf.Pair(50, start);
                        _dxf.Pair(51, end);
                        _dxf.Flag(73, ellipse.IsCounterClockwise);
                        break;
                    case DwgHatchSplineEdge spline:
                        WriteHatchSpline(spline);
                        break;
                }
            }
        }

        private static bool HasNoncollinearPoints(IEnumerable<DwgPoint2D> points)
        {
            using var iterator = points.GetEnumerator();
            if (!iterator.MoveNext())
            {
                return false;
            }

            var first = iterator.Current;
            do
            {
                if (!iterator.MoveNext())
                {
                    return false;
                }
            }
            while (iterator.Current == first);

            var (dx, dy) = Direction(iterator.Current, first);
            while (iterator.MoveNext())
            {
                var (x, y) = Direction(iterator.Current, first);
                if (dx * y != dy * x)
                {
                    return true;
                }
            }

            return false;

            static (double X, double Y) Direction(DwgPoint2D a, DwgPoint2D b)
            {
                double x = a.X - b.X, y = a.Y - b.Y;
                if (double.IsInfinity(x) || double.IsInfinity(y))
                {
                    (x, y) = (a.X / 2 - b.X / 2, a.Y / 2 - b.Y / 2);
                }

                // Power-of-two scaling avoids overflow in the cross product without rotating the direction.
                int shift = Math.ILogB(Math.Max(Math.Abs(x), Math.Abs(y)));
                return shift == int.MinValue ? (0, 0) : (Math.ScaleB(x, -shift), Math.ScaleB(y, -shift));
            }
        }

        /// <summary>The angles of a hatch arc in degrees, as stored unless its ends nearly meet.</summary>
        private static (double Start, double End)[] HatchArcSweeps(DwgHatchArcEdge arc)
        {
            double start = arc.StartAngleRadians, end = arc.EndAngleRadians;
            return Math.Abs(PhaseGap(start, end)) > NearbyHatchAngles * (Math.PI / 180)
                ? [(start * (180 / Math.PI), end * (180 / Math.PI))]
                : HatchEllipseSweeps(start, end, 1, arc.Radius, arc.IsCounterClockwise);
        }

        // Some readers take angles this close, in degrees, for the same one.
        private const double NearbyHatchAngles = 1e-6;

        /// <summary>
        /// The polar angles in degrees that a hatch ellipse has in DXF, for its stored start and end parameters. One that is
        /// nearly a whole turn is split in the middle. The entity is skipped when rounding moves an end too far.
        /// </summary>
        private static (double Start, double End)[] HatchEllipseSweeps(double start, double end, double ratio, double radius, bool ccw)
        {
            // DWG equal parameters denote a full turn. Use the explicit full range in DXF.
            if (IsWholeTurn(start, end, radius, ratio))
            {
                return [(0, 360)];
            }

            double gap = PhaseGap(start, end), first = Polar(start), last = Polar(end);
            // The ends of the curve join other edges, so they may move by a small part of the distance between them only.
            double middle = Math.IEEERemainder(start, Math.Tau) + gap / 2;
            double chord = EllipseChord(gap, middle, ratio);
            double reopenedFirst = Parameter(first), reopenedLast = Parameter(last);
            if (first == last || !(Displacement(start, reopenedFirst) <= 0.01 * chord) || !(Displacement(end, reopenedLast) <= 0.01 * chord))
            {
                throw Invalid("The ends of a curved boundary edge are too close together for DXF angles.");
            }

            double reopenedGap = PhaseGap(reopenedFirst, reopenedLast);
            bool nearby = Math.Abs(Math.IEEERemainder(last - first, 360)) <= NearbyHatchAngles
                || Math.Abs(reopenedGap) <= 1e-8;
            if (!nearby)
            {
                return [(first, last)];
            }

            // A near-full edge can be split; splitting a sweep that readers already collapse would only shorten it.
            if (gap > 0)
            {
                throw Invalid("The sweep of a curved boundary edge is too short for DXF readers.");
            }

            double split = Polar(middle + Math.PI);
            return [(first, split), (split, last)];

            // Both formats mirror clockwise angles. This conversion preserves that convention
            // because the polar angle of a mirrored ellipse parameter is itself mirrored.
            double Polar(double parameter)
            {
                parameter %= Math.Tau;
                double angle = Math.Atan2(ratio * Math.Sin(parameter), Math.Cos(parameter));
                return (angle < 0 ? angle + Math.Tau : angle) * (180 / Math.PI);
            }

            double Parameter(double degrees)
            {
                // Readers can unmirror clockwise angles by subtracting from 360, losing precision near zero.
                double polar = (ccw ? degrees : 360 - degrees) * (Math.PI / 180);
                double parameter = Math.Atan2(Math.Sin(polar), ratio * Math.Cos(polar));
                return ccw ? parameter : -parameter;
            }

            // How far a reader's point is from the stored one, for a major radius of 1.
            double Displacement(double parameter, double reopened) =>
                Math.Abs(PhaseGap(parameter, reopened)) * EllipsePointSpeed(parameter, ratio);
        }

        private static double EllipsePointSpeed(double parameter, double ratio) =>
            double.Hypot(Math.Sin(parameter), ratio * Math.Cos(parameter));

        private static double EllipseChord(double gap, double middle, double ratio) =>
            2 * Math.Abs(Math.Sin(gap / 2)) * EllipsePointSpeed(middle, ratio);

        private static bool IsWholeTurn(double start, double end, double radius, double ratio)
        {
            double gap = PhaseGap(start, end);
            if (gap == 0)
            {
                return true;
            }

            // Drawings store whole circles whose ends are some roundings apart. On a very large radius the same difference
            // of the angles is a real opening. A gap forwards is a whole turn only when the angles are a turn apart.
            return Math.Abs(gap) <= 1e-12 && (gap < 0 || Math.Abs(end - start) > Math.PI)
                && EllipseChord(gap, Math.IEEERemainder(start, Math.Tau) + gap / 2, ratio) * radius <= 1e-9;
        }

        /// <summary>The angle from <paramref name="start"/> to <paramref name="end"/>, at most half a turn either way.</summary>
        private static double PhaseGap(double start, double end)
        {
            start = Math.IEEERemainder(start, Math.Tau);
            end = Math.IEEERemainder(end, Math.Tau);
            double gap = end - start;
            // Across the half turn, subtract it from both before the difference, which would round a small gap away.
            return gap > Math.PI ? (end - Math.PI) - (start + Math.PI)
                : gap < -Math.PI ? (end + Math.PI) - (start - Math.PI)
                : gap;
        }

        private void WriteHatchSpline(DwgHatchSplineEdge spline)
        {
            var (knots, controls) = (spline.Knots, spline.ControlPoints);
            if (spline.Degree < 1 || controls.Count <= spline.Degree || knots.Count != controls.Count + spline.Degree + 1
                || !(knots[spline.Degree] < knots[controls.Count])
                || (spline.Weights is { } weights && weights.Count != controls.Count)
                || knots.Zip(knots.Skip(1)).Any(pair => !(pair.First <= pair.Second)))
            {
                throw Invalid("The curve definition of a boundary edge is incomplete or inconsistent.");
            }

            bool isRational = spline.IsRational && spline.Weights is not null;
            _dxf.Pair(72, 4);
            _dxf.Pair(94, spline.Degree);
            _dxf.Flag(73, isRational);
            _dxf.Flag(74, spline.IsPeriodic);
            _dxf.Pair(95, spline.Knots.Count);
            _dxf.Pair(96, spline.ControlPoints.Count);
            foreach (double knot in spline.Knots)
            {
                _dxf.Pair(40, knot);
            }

            for (int i = 0; i < spline.ControlPoints.Count; i++)
            {
                _dxf.Point(10, spline.ControlPoints[i]);
                if (isRational)
                {
                    _dxf.Pair(42, spline.Weights![i]);
                }
            }
        }

        private void WriteHatchPattern(DwgHatchData hatch)
        {
            _dxf.Angle(52, hatch.AngleRadians);
            _dxf.Pair(41, hatch.ScaleSpacing);
            _dxf.Flag(77, hatch.IsDouble == true);
            _dxf.Pair(78, hatch.PatternLines!.Count);
            foreach (var line in hatch.PatternLines)
            {
                _dxf.Angle(53, line.AngleRadians);
                _dxf.Pair(43, line.BasePoint.X);
                _dxf.Pair(44, line.BasePoint.Y);
                _dxf.Pair(45, line.Offset.X);
                _dxf.Pair(46, line.Offset.Y);
                _dxf.Pair(79, line.DashLengths.Count);
                foreach (double dash in line.DashLengths)
                {
                    _dxf.Pair(49, dash);
                }
            }
        }

        private void WriteGradient(DwgHatchGradient gradient)
        {
            _dxf.Pair(450, 1);
            _dxf.Pair(451, 0);
            _dxf.Pair(460, gradient.AngleRadians);
            _dxf.Pair(461, gradient.Shift);
            _dxf.Flag(452, gradient.IsSingleColor);
            _dxf.Pair(462, gradient.Tint);
            _dxf.Pair(453, gradient.Stops.Count);
            foreach (var stop in gradient.Stops)
            {
                _dxf.Pair(463, stop.Position);
                if (stop.ColorIndex is >= 1 and <= 255)
                {
                    _dxf.Pair(63, stop.ColorIndex); // for readers without true colours; not always stored
                }

                _dxf.Pair(421, (int)stop.Rgb);
            }

            _dxf.Text(470, gradient.Name);
        }
    }
}

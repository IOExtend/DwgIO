using DwgIO.Model;

namespace DwgIO.Dxf;

public static partial class DwgDxfExporter
{
    private sealed partial class DrawingWriter
    {
        // The header variables that AutoCAD 2007 DXF files have and the reader decodes, by the group code of their value.
        // Names of styles, layers and linetypes are written separately. File names and menus are left out.
        private static readonly (int Code, string[] Names)[] HeaderGroups =
        [
            (10, ["$INSBASE", "$EXTMIN", "$EXTMAX", "$LIMMIN", "$LIMMAX", "$UCSORG", "$UCSXDIR", "$UCSYDIR", "$UCSORGTOP",
                "$UCSORGBOTTOM", "$UCSORGLEFT", "$UCSORGRIGHT", "$UCSORGFRONT", "$UCSORGBACK", "$PINSBASE", "$PEXTMIN",
                "$PEXTMAX", "$PLIMMIN", "$PLIMMAX", "$PUCSORG", "$PUCSXDIR", "$PUCSYDIR", "$PUCSORGTOP", "$PUCSORGBOTTOM",
                "$PUCSORGLEFT", "$PUCSORGRIGHT", "$PUCSORGFRONT", "$PUCSORGBACK"]),
            (70, ["$ORTHOMODE", "$REGENMODE", "$FILLMODE", "$QTEXTMODE", "$MIRRTEXT", "$ATTMODE", "$DISPSILH", "$LIMCHECK",
                "$LUNITS", "$LUPREC", "$AUNITS", "$AUPREC", "$SKPOLY", "$USRTIMER", "$ANGDIR", "$PDMODE", "$SPLFRAME",
                "$SPLINETYPE", "$SPLINESEGS", "$SURFTAB1", "$SURFTAB2", "$SURFTYPE", "$SURFU", "$SURFV", "$UCSORTHOVIEW",
                "$PUCSORTHOVIEW", "$USERI1", "$USERI2", "$USERI3", "$USERI4", "$USERI5", "$WORLDVIEW", "$SHADEDGE", "$SHADEDIF",
                "$TILEMODE", "$MAXACTVP", "$PLIMCHECK", "$UNITMODE", "$VISRETAIN", "$PLINEGEN", "$PSLTSCALE", "$TREEDEPTH",
                "$CMLJUST", "$PROXYGRAPHICS", "$MEASUREMENT", "$INSUNITS", "$INTERSECTIONCOLOR", "$LOFTPARAM", "$TIMEZONE",
                "$DIMASO", "$DIMSHO", "$DIMTFILLCLR"]),
            (40, ["$ELEVATION", "$PELEVATION", "$SKETCHINC", "$FILLETRAD", "$THICKNESS", "$CHAMFERA", "$CHAMFERB", "$CHAMFERC",
                "$CHAMFERD", "$PDSIZE", "$PLINEWID", "$USERR1", "$USERR2", "$USERR3", "$USERR4", "$USERR5", "$CMLSCALE",
                "$PSVPSCALE", "$LENSLENGTH", "$CAMERAHEIGHT", "$STEPSPERSEC", "$STEPSIZE", "$3DDWFPREC", "$PSOLWIDTH",
                "$PSOLHEIGHT", "$LOFTANG1", "$LOFTANG2", "$LOFTMAG1", "$LOFTMAG2", "$LATITUDE", "$LONGITUDE",
                "$NORTHDIRECTION", "$SHADOWPLANELOCATION"]),
            (280, ["$ENDCAPS", "$JOINSTYLE", "$SORTENTS", "$INDEXCTL", "$HIDETEXT", "$HALOGAP",
                "$INTERSECTIONDISPLAY", "$DIMASSOC", "$LOFTNORMALS", "$LIGHTGLYPHDISPLAY", "$TILEMODELIGHTSYNCH", "$SOLIDHIST",
                "$SHOWHIST", "$DWFFRAME", "$DGNFRAME", "$CSHADOW"]),
            (290, ["$LWDISPLAY", "$XEDIT", "$PSTYLEMODE", "$EXTNAMES", "$OLESTARTUP", "$CAMERADISPLAY"]),
            (370, ["$CELWEIGHT"]),
            (62, ["$CECOLOR", "$INTERFERECOLOR"]),
            (1, ["$HYPERLINKBASE", "$PROJECTNAME", "$STYLESHEET"]),
            (2, ["$FINGERPRINTGUID", "$VERSIONGUID"]),
        ];

        // Zero is not a meaningful value for these scales and sizes, so it is left out.
        private static readonly string[] PositiveVariables = ["$LTSCALE", "$CELTSCALE", "$TEXTSIZE", "$TRACEWID"];

        // Dimension variables with their group code in the HEADER section and in a DIMSTYLE record.
        private static readonly (string Name, int Header, int Style)[] DimensionVariables =
        [
            ("$DIMPOST", 1, 3), ("$DIMAPOST", 1, 4), ("$DIMSCALE", 40, 40), ("$DIMASZ", 40, 41), ("$DIMEXO", 40, 42),
            ("$DIMDLI", 40, 43), ("$DIMEXE", 40, 44), ("$DIMRND", 40, 45), ("$DIMDLE", 40, 46), ("$DIMTP", 40, 47),
            ("$DIMTM", 40, 48), ("$DIMFXL", 40, 49),
            // The jog angle is in radians in HEADER but in degrees in DIMSTYLE.
            ("$DIMJOGANG", 40, 50), ("$DIMTFILL", 70, 69), ("$DIMTOL", 70, 71), ("$DIMLIM", 70, 72), ("$DIMTIH", 70, 73),
            ("$DIMTOH", 70, 74), ("$DIMSE1", 70, 75), ("$DIMSE2", 70, 76), ("$DIMTAD", 70, 77), ("$DIMZIN", 70, 78),
            ("$DIMAZIN", 70, 79), ("$DIMARCSYM", 70, 90), ("$DIMTXT", 40, 140), ("$DIMCEN", 40, 141), ("$DIMTSZ", 40, 142),
            ("$DIMALTF", 40, 143), ("$DIMLFAC", 40, 144), ("$DIMTVP", 40, 145), ("$DIMTFAC", 40, 146), ("$DIMGAP", 40, 147),
            ("$DIMALTRND", 40, 148), ("$DIMALT", 70, 170), ("$DIMALTD", 70, 171), ("$DIMTOFL", 70, 172), ("$DIMSAH", 70, 173),
            ("$DIMTIX", 70, 174), ("$DIMSOXD", 70, 175), ("$DIMCLRD", 70, 176), ("$DIMCLRE", 70, 177), ("$DIMCLRT", 70, 178),
            ("$DIMADEC", 70, 179), ("$DIMDEC", 70, 271), ("$DIMTDEC", 70, 272), ("$DIMALTU", 70, 273), ("$DIMALTTD", 70, 274),
            ("$DIMAUNIT", 70, 275), ("$DIMFRAC", 70, 276), ("$DIMLUNIT", 70, 277), ("$DIMDSEP", 70, 278), ("$DIMTMOVE", 70, 279),
            ("$DIMJUST", 70, 280), ("$DIMSD1", 70, 281), ("$DIMSD2", 70, 282), ("$DIMTOLJ", 70, 283), ("$DIMTZIN", 70, 284),
            ("$DIMALTZ", 70, 285), ("$DIMALTTZ", 70, 286), ("$DIMUPT", 70, 288), ("$DIMATFIT", 70, 289), ("$DIMFXLON", 70, 290),
            ("$DIMLWD", 70, 371), ("$DIMLWE", 70, 372),
        ];

        private void WriteHeader()
        {
            _dxf.Section("HEADER");
            _dxf.Pair(9, "$ACADVER");
            _dxf.Pair(1, "AC1021");
            _dxf.Pair(9, "$DWGCODEPAGE");
            _dxf.Pair(3, "ANSI_1252"); // strings are UTF-8 since AC1021; the variable stays for older readers
            _dxf.Pair(9, "$HANDSEED");
            _dxf.Handle(5, _lastHandle ?? _dxf.NextHandle);
            if (_header is not { } header)
            {
                _dxf.EndSection();
                return;
            }

            foreach (var (code, names) in HeaderGroups)
            {
                foreach (string name in names)
                {
                    WriteVariable(name, name, code);
                }
            }

            WriteVariable("$OBSCUREDCOLOR", "$OBSCOLOR", 70);
            WriteVariable("$OBSCUREDLTYPE", "$OBSLTYPE", 280);
            WriteVariable("$ANGBASE", "$ANGBASE", 50);
            if (header.Variables.GetValueOrDefault("$XCLIPFRAME") is byte clipFrame)
            {
                _dxf.Pair(9, "$XCLIPFRAME");
                _dxf.Flag(290, clipFrame == 1); // 2, shown but not plotted, came later
            }

            foreach (string name in PositiveVariables)
            {
                if (header.Variables.TryGetValue(name, out object? value) && value is double and > 0)
                {
                    WriteVariable(name, name, 40);
                }
            }

            foreach (var (name, code, _) in DimensionVariables)
            {
                WriteVariable(name, name, code);
            }

            // The drawing stores universal time only, so it also stands in for the local time.
            WriteTime("$TDCREATE", header.CreatedUtc);
            WriteTime("$TDUCREATE", header.CreatedUtc);
            WriteTime("$TDUPDATE", header.ModifiedUtc);
            WriteTime("$TDUUPDATE", header.ModifiedUtc);
            foreach (string name in (string[])["$TDINDWG", "$TDUSRTIMER"])
            {
                if (header.Variables.TryGetValue(name, out object? value) && value is TimeSpan duration)
                {
                    _dxf.Pair(9, name);
                    _dxf.Pair(40, duration.TotalDays);
                }
            }

            WriteName("$CLAYER", 8, _layerIndexByHandle.TryGetValue(header.Handles.CurrentLayer, out int layerIndex)
                ? _layers[layerIndex].Name : "0");
            WriteName("$CELTYPE", 6, header.Handles.CurrentLinetype == 0 ? BuiltInLinetype(ByLayer)
                : _linetypesByHandle.GetValueOrDefault(header.Handles.CurrentLinetype, BuiltInLinetype(ByLayer)));
            WriteName("$TEXTSTYLE", 7, StyleOf(header.Handles.CurrentTextStyle).Name);
            WriteName("$DIMTXSTY", 7, StyleOf(header.Variables.GetValueOrDefault("$DIMTXSTY") is ulong dimTextStyle ? dimTextStyle : 0).Name);
            WriteName("$DIMSTYLE", 2, Standard);
            foreach (var (variable, _, name, _) in DimensionLinetypes())
            {
                WriteName(variable, 6, name);
            }

            // The arrowhead blocks are written by name. A handle that is not a block in the file is left out.
            foreach ((string name, string source) in (ReadOnlySpan<(string, string)>)
                [("$DIMLDRBLK", "$DIMLDRBLK"), ("$DIMBLK", "$DIMBLK"), ("$DIMBLK1", "$DIMBLK1"), ("$DIMBLK2", "$DIMBLK2")])
            {
                if (header.Variables.GetValueOrDefault(source) is ulong blockHandle
                    && _blocksByHandle.TryGetValue(blockHandle, out var block))
                {
                    WriteName(name, 1, block.Name);
                }
            }

            // A plot style set by object needs $CEPSNID, which the reader does not decode.
            if (header.Variables.GetValueOrDefault("$CEPSNTYPE") is short plotStyleType and >= 0 and <= 2)
            {
                _dxf.Pair(9, "$CEPSNTYPE");
                _dxf.Pair(380, (int)plotStyleType);
            }

            _dxf.EndSection();

            void WriteName(string name, int code, string value)
            {
                _dxf.Pair(9, name);
                _dxf.Pair(code, value);
            }

            void WriteTime(string name, DateTime? time)
            {
                if (time is { } value)
                {
                    // The Julian day number of the date plus the part of the day since midnight, not since noon.
                    _dxf.Pair(9, name);
                    _dxf.Pair(40, 2451545 + (value - new DateTime(2000, 1, 1, 0, 0, 0, value.Kind)).TotalDays);
                }
            }

            void WriteVariable(string source, string name, int code)
            {
                // The variables map also contains fallback values for unrepresentable current settings.
                if ((source == "$CECOLOR" && !CanWriteCurrentColor(header))
                    || (source == "$CELWEIGHT" && !CanWriteCurrentLineWeight(header)))
                {
                    return;
                }

                if (header.Variables.TryGetValue(source, out object? value) && IsWritable(source, value, code))
                {
                    _dxf.Pair(9, name);
                    WriteValue(code, value);
                }
            }
        }

        // An angle in degrees must stay finite after conversion, or DXF readers cannot store it.
        private static bool IsFiniteAngle(double radians) => double.IsFinite(radians * (180 / Math.PI));

        private static double WritableAngle(double radians) => IsFiniteAngle(radians) ? radians : 0;

        private static bool IsWritable(string name, object value, int code) => value switch
        {
            // An invalid display setting must not change insertion units or suppress its valid neighbours.
            short format when name == "$LUNITS" => format is >= 1 and <= 5,
            short format when name == "$AUNITS" => format is >= 0 and <= 4,
            short precision when name is "$LUPREC" or "$AUPREC" => precision is >= 0 and <= 8,
            short mode when name == "$UNITMODE" => mode is 0 or 1,
            int measurement when name == "$MEASUREMENT" => measurement is 0 or 1,
            short setting when code == 70 => IsValidEditingSetting(name, setting),
            double increment when name == "$SKETCHINC" => double.IsFinite(increment) && increment > 0,
            double length when name is "$PLINEWID" or "$FILLETRAD" or "$CHAMFERA" or "$CHAMFERB" or "$CHAMFERC"
                => double.IsFinite(length) && length >= 0,
            // AutoCAD accepts jog angles from 5 through 90 degrees.
            double angle when name == "$DIMJOGANG" => angle >= Math.PI / 36 && angle <= Math.PI / 2,
            double number => double.IsFinite(number) && (code == 40 || (code == 50 && IsFiniteAngle(number))),
            DwgPoint2D point => double.IsFinite(point.X) && double.IsFinite(point.Y) && code == 10,
            DwgPoint3D point => double.IsFinite(point.X) && double.IsFinite(point.Y) && double.IsFinite(point.Z) && code == 10,
            string => code is 1 or 2,
            bool or byte or short or int or DwgInsUnits => code is 62 or >= 70,
            _ => false,
        };

        private void WriteValue(int code, object value)
        {
            switch (value)
            {
                case double number when code == 50: _dxf.Angle(code, number); break;
                case double number: _dxf.Pair(code, number); break;
                case DwgPoint2D point: _dxf.Point(code, point); break;
                case DwgPoint3D point: _dxf.Point(code, point); break;
                case string text: _dxf.Text(code, text); break;
                case bool flag: _dxf.Flag(code, flag); break;
                // AC1021 has no US survey units.
                case DwgInsUnits units: _dxf.Pair(code, units <= DwgInsUnits.Parsecs ? (int)units : 0); break;
                default: _dxf.Pair(code, Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture)); break;
            }
        }

        private static readonly (string Variable, int Code)[] DimensionLinetypeCodes =
            [("$DIMLTYPE", 345), ("$DIMLTEX1", 346), ("$DIMLTEX2", 347)];

        // HEADER uses the exported name, DIMSTYLE the matching LTYPE record handle.
        // Built-ins may have been consolidated and source handles can be reassigned.
        private IEnumerable<(string Variable, int Code, string Name, ulong Handle)> DimensionLinetypes()
        {
            if (_header is null)
                yield break;

            foreach (var (variable, code) in DimensionLinetypeCodes)
            {
                if (_header.Variables.GetValueOrDefault(variable) is ulong source && source != 0
                    && _linetypesByHandle.TryGetValue(source, out var name))
                {
                    var record = _linetypes.Find(l => l.Name == name);
                    yield return (variable, code, name, record.Handle);
                }
            }
        }

        /// <summary>
        /// The only dimension style. The reader does not decode DIMSTYLE records, so it gets the current dimension
        /// variables of the drawing.
        /// </summary>
        private void WriteDimensionStyle()
        {
            BeginRecord("DIMSTYLE", _dxf.NewHandle(), _dimStyleTable, "AcDbDimStyleTableRecord", handleCode: 105);
            _dxf.Pair(2, Standard);
            _dxf.Pair(70, 0);
            foreach (var (name, headerCode, code) in DimensionVariables)
            {
                if (_header?.Variables.TryGetValue(name, out object? value) == true && IsWritable(name, value, headerCode))
                {
                    WriteValue(code, value);
                }
            }

            ulong textStyle = _header?.Variables.GetValueOrDefault("$DIMTXSTY") is ulong handle ? handle : 0;
            _dxf.Handle(340, StyleOf(textStyle).Handle);
            // Arrowhead block references, as the handles of the BLOCK_RECORD entries in the file.
            foreach ((int code, string name) in (ReadOnlySpan<(int, string)>)
                [(341, "$DIMLDRBLK"), (342, "$DIMBLK"), (343, "$DIMBLK1"), (344, "$DIMBLK2")])
            {
                if (_header?.Variables.GetValueOrDefault(name) is ulong blockHandle
                    && _blocksByHandle.TryGetValue(blockHandle, out var block))
                {
                    _dxf.Handle(code, block.Record);
                }
            }

            foreach (var (_, code, _, linetype) in DimensionLinetypes())
            {
                _dxf.Handle(code, linetype);
            }

            // DXF stores the fill colour as group 70 after the style flags, which also use group 70.
            if (_header?.Variables.GetValueOrDefault("$DIMTFILLCLR") is short fillColor)
            {
                _dxf.Pair(70, (int)fillColor);
            }
        }

        // Class-defined entities that this export writes, with the names a reader needs to recognize them.
        private static readonly (string DxfName, string ClassName, string Application, int ProxyFlags, bool IsEntity)[] WrittenClasses =
        [
            ("ARC_DIMENSION", "AcDbArcDimension", "ACDB_ARCDIMENSION_CLASS", 1025, true),
            ("MULTILEADER", "AcDbMLeader", "ACDB_MLEADER_CLASS", 1025, true),
            ("MLEADERSTYLE", "AcDbMLeaderStyle", "ACDB_MLEADERSTYLE_CLASS", 4095, false),
            ("ACDBPLACEHOLDER", "AcDbPlaceHolder", "ObjectDBX Classes", 0, false),
        ];

        private void WriteClasses()
        {
            _dxf.Section("CLASSES");
            foreach (var (dxfName, className, application, proxyFlags, isEntity) in WrittenClasses)
            {
                var stored = _document.Classes.FirstOrDefault(c => c.DxfName == dxfName);
                _dxf.Pair(0, "CLASS");
                _dxf.Pair(1, dxfName);
                _dxf.Pair(2, className);
                _dxf.Text(3, stored is { AppName.Length: > 0 } ? stored.AppName : application);
                _dxf.Pair(90, stored?.ProxyFlags ?? proxyFlags);
                _dxf.Pair(91, 0);
                _dxf.Pair(280, 0);
                _dxf.Flag(281, isEntity);
            }

            _dxf.EndSection();
        }

        private string BuiltInLinetype(string name) =>
            _linetypes.Find(l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Name;

        /// <summary>The dictionaries and layouts that make the file complete.</summary>
        private void WriteObjects()
        {
            ulong root = _dxf.NewHandle(), groups = _dxf.NewHandle(), layouts = _dxf.NewHandle(), plotStyles = _dxf.NewHandle(),
                leaderStyles = _dxf.NewHandle();
            var sheets = _blocks.Where(b => b.Layout is not null).ToList();
            BeginDictionary(root, 0);
            Entry("ACAD_GROUP", groups);
            Entry("ACAD_LAYOUT", layouts);
            Entry("ACAD_MLEADERSTYLE", leaderStyles);
            Entry("ACAD_PLOTSTYLENAME", plotStyles);
            BeginDictionary(groups, root);
            BeginDictionary(layouts, root);
            foreach (var sheet in sheets)
            {
                Entry(sheet.Layout!.Value.Name, sheet.Layout.Value.Handle);
            }

            BeginDictionary(leaderStyles, root);
            Entry(Standard, _multiLeaderStyle);

            BeginDictionary(plotStyles, root, "ACDBDICTIONARYWDFLT");
            Entry("Normal", _plotStyle);
            _dxf.Pair(100, "AcDbDictionaryWithDefault");
            _dxf.Handle(340, _plotStyle);
            BeginObject("ACDBPLACEHOLDER", _plotStyle, plotStyles);

            for (int i = 0; i < sheets.Count; i++)
            {
                WriteLayout(sheets[i], i, layouts);
            }

            WriteMultiLeaderStyle(leaderStyles);

            void BeginObject(string type, ulong handle, ulong owner)
            {
                _dxf.Pair(0, type);
                _dxf.Handle(5, handle);
                _dxf.Handle(330, owner);
            }

            void BeginDictionary(ulong handle, ulong owner, string type = "DICTIONARY")
            {
                BeginObject(type, handle, owner);
                _dxf.Pair(100, "AcDbDictionary");
                _dxf.Pair(281, 1);
            }

            void Entry(string name, ulong handle)
            {
                _dxf.Pair(3, name);
                _dxf.Handle(350, handle);
            }
        }

        private void WriteLayout(Space space, int tab, ulong dictionary)
        {
            bool isModel = space.Kind == DwgSpace.Model;
            _dxf.Pair(0, "LAYOUT");
            _dxf.Handle(5, space.Layout!.Value.Handle);
            _dxf.Handle(330, dictionary);
            // The reader does not decode plot settings: no printer, no paper and a scale of 1:1.
            _dxf.Pair(100, "AcDbPlotSettings");
            _dxf.Pair(1, "");
            _dxf.Pair(2, "none_device");
            _dxf.Pair(4, "");
            _dxf.Pair(6, "");
            foreach (int code in (int[])[40, 41, 42, 43, 44, 45, 46, 47, 48, 49, 140, 141])
            {
                _dxf.Pair(code, 0.0);
            }

            _dxf.Pair(142, 1.0);
            _dxf.Pair(143, 1.0);
            _dxf.Pair(70, isModel ? 1712 : 688);
            _dxf.Pair(72, _header?.Measurement == 1 ? 1 : 0);
            _dxf.Pair(73, 0);
            _dxf.Pair(74, isModel ? 0 : 5);
            _dxf.Pair(7, "");
            _dxf.Pair(75, 16);
            _dxf.Pair(147, 1.0);
            _dxf.Pair(148, 0.0);
            _dxf.Pair(149, 0.0);

            _dxf.Pair(100, "AcDbLayout");
            _dxf.Pair(1, space.Layout.Value.Name);
            _dxf.Pair(70, 1);
            _dxf.Pair(71, tab);
            // The header has the limits, extents and insertion base of model space and the sheet it names as active only.
            // A sheet the exporter picked as a fallback is not that sheet, so it receives none of them.
            var (limMin, limMax, extMin, extMax, insBase) = _header is not { } header ? default
                : isModel ? (header.LimMin, header.LimMax, header.ExtMin, header.ExtMax, header.InsBase)
                : space == _activePaperSpace && space.Info is { } sheet && header.Handles.PaperSpaceBlockRecord == sheet.Handle
                    ? (header.PLimMin, header.PLimMax, header.PExtMin, header.PExtMax, header.PInsBase)
                : default;
            WritePoint(10, new(limMin.X, limMin.Y, 0), is2D: true);
            WritePoint(11, new(limMax.X, limMax.Y, 0), is2D: true);
            WritePoint(12, insBase);
            WritePoint(14, extMin);
            WritePoint(15, extMax);
            _dxf.Pair(146, 0.0);
            _dxf.Vector(13, 0, 0, 0);
            _dxf.Vector(16, 1, 0, 0);
            _dxf.Vector(17, 0, 1, 0);
            _dxf.Pair(76, 0);
            _dxf.Handle(330, space.Record);
            if (space.LastActiveViewport is ulong active && space.Entities.Exists(e => e.Kind == DwgEntityKind.Viewport && e.Handle == active)
                && WrittenHandle(active) is ulong viewport)
            {
                _dxf.Handle(331, viewport);
            }

            void WritePoint(int code, DwgPoint3D point, bool is2D = false)
            {
                point = double.IsFinite(point.X) && double.IsFinite(point.Y) && double.IsFinite(point.Z) ? point : default;
                if (is2D)
                {
                    _dxf.Point(code, new DwgPoint2D(point.X, point.Y));
                }
                else
                {
                    _dxf.Point(code, point);
                }
            }
        }

        /// <summary>
        /// The style that every MULTILEADER refers to. The reader does not decode MLEADERSTYLE objects; the entities store
        /// all their values themselves.
        /// </summary>
        private void WriteMultiLeaderStyle(ulong dictionary)
        {
            const int byBlockColor = -1056964608; // 0xC1000000
            _dxf.Pair(0, "MLEADERSTYLE");
            _dxf.Handle(5, _multiLeaderStyle);
            _dxf.Handle(330, dictionary);
            _dxf.Pair(100, "AcDbMLeaderStyle");
            _dxf.Pair(170, 2);
            _dxf.Pair(171, 1);
            _dxf.Pair(172, 0);
            _dxf.Pair(90, 2);
            _dxf.Pair(40, 0.0);
            _dxf.Pair(41, 0.0);
            _dxf.Pair(173, 1);
            _dxf.Pair(91, byBlockColor);
            _dxf.Handle(340, _linetypes.Find(l => l.Name == BuiltInLinetype(ByBlock)).Handle);
            _dxf.Pair(92, -2);
            _dxf.Pair(290, 1);
            _dxf.Pair(42, 2.0);
            _dxf.Pair(291, 1);
            _dxf.Pair(43, 8.0);
            _dxf.Pair(3, Standard);
            _dxf.Pair(44, 4.0);
            _dxf.Pair(300, "");
            _dxf.Handle(342, StyleOf(null).Handle);
            _dxf.Pair(174, 1);
            _dxf.Pair(178, 1);
            _dxf.Pair(175, 1);
            _dxf.Pair(176, 0);
            _dxf.Pair(93, byBlockColor);
            _dxf.Pair(45, 4.0);
            _dxf.Pair(292, 0);
            _dxf.Pair(297, 0);
            _dxf.Pair(46, 4.0);
            _dxf.Pair(94, byBlockColor);
            _dxf.Pair(47, 1.0);
            _dxf.Pair(49, 1.0);
            _dxf.Pair(140, 1.0);
            _dxf.Pair(293, 1);
            _dxf.Pair(141, 0.0);
            _dxf.Pair(294, 1);
            _dxf.Pair(177, 0);
            _dxf.Pair(142, 1.0);
            _dxf.Pair(295, 0);
            _dxf.Pair(296, 0);
            _dxf.Pair(143, 3.75);
        }
    }
}

using System.Buffers.Binary;
using System.Text;
using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// Parses the <c>AcDb:Header</c> section into <see cref="DwgHeaderVariables"/>.
/// </summary>
/// <remarks>
/// Fields are read in the documented order (ODA specification, header variables section) through the
/// R2007+ camera, loft, location and visual style tail; the four undocumented shorts after it are not read.
/// R2004 keeps strings and handles inline in the data stream. From R2007 on, strings live in a string
/// stream at the end of the data and handles (except <c>$HANDSEED</c>) in a handle stream that follows the
/// data's size in bits. Every documented field is also recorded by name, in the order it is stored.
/// </remarks>
internal static class HeaderParser
{
    // Longest duration TimeSpan can hold; a larger stored day count is not a usable value.
    private const uint MaxDurationDays = 10_000_000;
    private const string Section = "AcDb:Header";

    internal static ReadOnlySpan<byte> StartSentinel =>
        [0xCF, 0x7B, 0x1F, 0x23, 0xFD, 0xDE, 0x38, 0xA9, 0x5F, 0x7C, 0x68, 0xB8, 0x4E, 0x6D, 0x33, 0x5F];

    private static ReadOnlySpan<byte> EndSentinel =>
        [0x30, 0x84, 0xE0, 0xDC, 0x02, 0x21, 0xC7, 0x56, 0xA0, 0x83, 0x97, 0x47, 0xB1, 0x92, 0xCC, 0xA0];

    // The trailing CRC (2 bytes) and end sentinel (16 bytes) after the declared payload.
    private const int TrailerLength = 18;

    /// <summary>Parses a decompressed <c>AcDb:Header</c> section of an R2000 or later drawing.</summary>
    /// <param name="bytes">The section bytes, starting with the sentinel.</param>
    /// <param name="year">Release year of the drawing (2004, 2010, 2013, 2018).</param>
    /// <param name="codepage">DWG codepage value for inline 8-bit strings.</param>
    /// <param name="templateMeasurement"><c>$MEASUREMENT</c> from <c>AcDb:Template</c>, when known.</param>
    /// <param name="maintenanceVersion">Maintenance version from the file header; R2010 and R2013 files store
    /// a second 32-bit size word only when it is above 3.</param>
    /// <param name="requireTrailer">Requires the two CRC bytes and the 16-byte end sentinel at the declared
    /// payload boundary; standalone header inspection sets this.</param>
    public static DwgHeaderVariables Parse(
        byte[] bytes,
        int year,
        ushort codepage,
        int? templateMeasurement = null,
        int maintenanceVersion = 0,
        bool requireTrailer = false)
    {
        if (year < 2000)
        {
            throw new DwgException($"{Section}: the R13-R14 header layout is not supported.");
        }

        if (bytes.Length < 20)
        {
            throw new DwgException($"{Section} is too short ({bytes.Length} bytes).");
        }

        if (!bytes.AsSpan(0, 16).SequenceEqual(StartSentinel))
        {
            throw new DwgException($"{Section} is missing the expected start sentinel.");
        }

        uint dataSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(16, 4));
        bool hasSizeHighWord = (year >= 2010 && maintenanceVersion > 3) || year >= 2018;
        int payloadOffset = hasSizeHighWord ? 24 : 20;
        if (dataSize == 0)
        {
            throw new DwgException($"{Section} payload is empty.");
        }

        if (payloadOffset + (long)dataSize > bytes.Length)
        {
            throw new DwgException(
                $"{Section} declares {dataSize} bytes at offset {payloadOffset}, exceeding section length {bytes.Length}.");
        }

        int payloadEnd = payloadOffset + (int)dataSize;
        if (requireTrailer)
        {
            if (bytes.Length - payloadEnd < TrailerLength)
            {
                throw new DwgException($"{Section} is missing the two CRC bytes and the expected end sentinel.");
            }

            if (!bytes.AsSpan(payloadEnd + 2, 16).SequenceEqual(EndSentinel))
            {
                throw new DwgException($"{Section} is missing the expected end sentinel.");
            }
        }

        byte[] data = bytes[payloadOffset..payloadEnd];
        Encoding encoding = MetadataByteCursor.GetEncoding(codepage);
        var fields = year >= 2007
            ? HeaderFieldReader.ForSeparateStreams(data, year, encoding)
            : HeaderFieldReader.ForInlineStreams(data, year, encoding);
        return ReadVariables(fields, year, templateMeasurement);
    }

    private static DwgHeaderVariables ReadVariables(HeaderFieldReader f, int year, int? templateMeasurement)
    {
        bool r2004Plus = year >= 2004;
        bool r2007Plus = year >= 2007;
        bool r2010Plus = year >= 2010;
        bool r2013Plus = year >= 2013;

        if (r2013Plus)
        {
            f.Record("$REQUIREDVERSIONS", (long)f.Bll());
        }

        f.SkipBd(4); // unknown doubles
        f.SkipTv(4); // unknown strings
        f.SkipBl(2); // unknown longs
        if (!r2004Plus)
        {
            f.SkipH(1); // current viewport entity header
        }

        f.Bits("$DIMASO", "$DIMSHO");
        bool plineGen = f.B("$PLINEGEN");
        bool orthoMode = f.B("$ORTHOMODE");
        f.Bits("$REGENMODE");
        bool fillMode = f.B("$FILLMODE");
        bool qTextMode = f.B("$QTEXTMODE");
        bool psltscale = f.B("$PSLTSCALE");
        bool limCheck = f.B("$LIMCHECK");
        if (r2004Plus)
        {
            f.SkipB(1); // undocumented
        }

        f.Bits("$USRTIMER", "$SKPOLY");
        bool angDir = f.B("$ANGDIR");
        f.Bits("$SPLFRAME");
        bool mirrText = f.B("$MIRRTEXT");
        f.Bits("$WORLDVIEW", "$TILEMODE");
        bool pLimCheck = f.B("$PLIMCHECK");
        f.Bits("$VISRETAIN", "$DISPSILH", "$PELLIPSE");

        f.Shorts("$PROXYGRAPHICS", "$TREEDEPTH");
        short lUnits = f.Bs("$LUNITS");
        short lUprec = f.Bs("$LUPREC");
        short aUnits = f.Bs("$AUNITS");
        short aUprec = f.Bs("$AUPREC");
        f.Shorts("$ATTMODE");
        short pdMode = f.Bs("$PDMODE");
        if (r2004Plus)
        {
            f.SkipBl(3); // unknown longs
        }

        f.Shorts("$USERI1", "$USERI2", "$USERI3", "$USERI4", "$USERI5");
        f.Shorts("$SPLINESEGS", "$SURFU", "$SURFV", "$SURFTYPE", "$SURFTAB1", "$SURFTAB2", "$SPLINETYPE",
            "$SHADEDGE", "$SHADEDIF", "$UNITMODE", "$MAXACTVP", "$ISOLINES", "$CMLJUST", "$TEXTQLTY");

        double ltScale = f.Bd("$LTSCALE");
        double textSize = f.Bd("$TEXTSIZE");
        double traceWid = f.Bd("$TRACEWID");
        double sketchInc = f.Bd("$SKETCHINC");
        double filletRad = f.Bd("$FILLETRAD");
        double thickness = f.Bd("$THICKNESS");
        f.Doubles("$ANGBASE");
        double pdSize = f.Bd("$PDSIZE");
        double plineWid = f.Bd("$PLINEWID");
        f.Doubles("$USERR1", "$USERR2", "$USERR3", "$USERR4", "$USERR5");
        double chamferA = f.Bd("$CHAMFERA");
        double chamferB = f.Bd("$CHAMFERB");
        double chamferC = f.Bd("$CHAMFERC");
        f.Doubles("$CHAMFERD", "$FACETRES", "$CMLSCALE");
        double ceLtScale = f.Bd("$CELTSCALE");

        string menuName = f.Tv("$MENUNAME");
        var created = ToUtc(f.Bl(), f.Bl());
        var modified = ToUtc(f.Bl(), f.Bl());
        f.RecordIfPresent("$TDCREATE", created);
        f.RecordIfPresent("$TDUPDATE", modified);
        if (r2004Plus)
        {
            f.SkipBl(3); // unknown longs
        }

        f.RecordIfPresent("$TDINDWG", ToDuration(f.Bl(), f.Bl()));
        f.RecordIfPresent("$TDUSRTIMER", ToDuration(f.Bl(), f.Bl()));
        var (ceColorIndex, ceColorRgb, ceColorDecoded) = f.Cmc("$CECOLOR");

        // HANDSEED stays in the data stream in every release, unlike the handle references below.
        ulong handseed = f.HandseedInDataStream();
        f.Record("$HANDSEED", handseed);
        ulong currentLayer = f.H("$CLAYER");
        ulong textStyle = f.H("$TEXTSTYLE");
        ulong linetype = f.H("$CELTYPE");
        ulong material = r2007Plus ? f.H("$CMATERIAL") : 0;
        ulong dimStyle = f.H("$DIMSTYLE");
        ulong mlineStyle = f.H("$CMLSTYLE");
        f.Doubles("$PSVPSCALE");

        // Paper space.
        var pInsBase = f.Point3D("$PINSBASE");
        var pExtMin = f.Point3D("$PEXTMIN");
        var pExtMax = f.Point3D("$PEXTMAX");
        var pLimMin = f.RawPoint2D("$PLIMMIN");
        var pLimMax = f.RawPoint2D("$PLIMMAX");
        f.Doubles("$PELEVATION");
        ReadUcs(f, "$P");

        // Model space.
        var insBase = f.Point3D("$INSBASE");
        var extMin = f.Point3D("$EXTMIN");
        var extMax = f.Point3D("$EXTMAX");
        var limMin = f.RawPoint2D("$LIMMIN");
        var limMax = f.RawPoint2D("$LIMMAX");
        f.Doubles("$ELEVATION");
        ReadUcs(f, "$");

        f.Texts("$DIMPOST", "$DIMAPOST");
        double dimScale = f.Bd("$DIMSCALE");
        f.Doubles("$DIMASZ", "$DIMEXO", "$DIMDLI", "$DIMEXE", "$DIMRND", "$DIMDLE", "$DIMTP", "$DIMTM");
        if (r2007Plus)
        {
            f.Doubles("$DIMFXL", "$DIMJOGANG");
            f.Shorts("$DIMTFILL");
            _ = f.Cmc("$DIMTFILLCLR");
        }

        f.Bits("$DIMTOL", "$DIMLIM", "$DIMTIH", "$DIMTOH", "$DIMSE1", "$DIMSE2");
        f.Shorts("$DIMTAD", "$DIMZIN", "$DIMAZIN");
        if (r2007Plus)
        {
            f.Shorts("$DIMARCSYM");
        }

        f.Doubles("$DIMTXT", "$DIMCEN", "$DIMTSZ", "$DIMALTF", "$DIMLFAC", "$DIMTVP", "$DIMTFAC", "$DIMGAP",
            "$DIMALTRND");
        f.Bits("$DIMALT");
        f.Shorts("$DIMALTD");
        f.Bits("$DIMTOFL", "$DIMSAH", "$DIMTIX", "$DIMSOXD");
        _ = f.Cmc("$DIMCLRD");
        _ = f.Cmc("$DIMCLRE");
        _ = f.Cmc("$DIMCLRT");
        f.Shorts("$DIMADEC", "$DIMDEC", "$DIMTDEC", "$DIMALTU", "$DIMALTTD", "$DIMAUNIT", "$DIMFRAC",
            "$DIMLUNIT", "$DIMDSEP", "$DIMTMOVE", "$DIMJUST");
        f.Bits("$DIMSD1", "$DIMSD2");
        f.Shorts("$DIMTOLJ", "$DIMTZIN", "$DIMALTZ", "$DIMALTTZ");
        f.Bits("$DIMUPT");
        f.Shorts("$DIMATFIT");
        if (r2007Plus)
        {
            f.Bits("$DIMFXLON");
        }

        if (r2010Plus)
        {
            f.Bits("$DIMTXTDIRECTION");
            f.Doubles("$DIMALTMZF");
            f.Texts("$DIMALTMZS");
            f.Doubles("$DIMMZF");
            f.Texts("$DIMMZS");
        }

        f.HandleRefs("$DIMTXSTY", "$DIMLDRBLK", "$DIMBLK", "$DIMBLK1", "$DIMBLK2");
        if (r2007Plus)
        {
            f.HandleRefs("$DIMLTYPE", "$DIMLTEX1", "$DIMLTEX2");
        }

        f.Shorts("$DIMLWD", "$DIMLWE");

        ulong blockControl = f.H("BLOCK_CONTROL");
        ulong layerControl = f.H("LAYER_CONTROL");
        ulong styleControl = f.H("STYLE_CONTROL");
        ulong linetypeControl = f.H("LTYPE_CONTROL");
        ulong viewControl = f.H("VIEW_CONTROL");
        ulong ucsControl = f.H("UCS_CONTROL");
        ulong vportControl = f.H("VPORT_CONTROL");
        ulong appIdControl = f.H("APPID_CONTROL");
        ulong dimStyleControl = f.H("DIMSTYLE_CONTROL");
        if (!r2004Plus)
        {
            f.SkipH(1); // viewport entity header control (R13-R2000)
        }

        ulong groupDictionary = f.H("DICTIONARY_ACAD_GROUP");
        ulong mlineStyleDictionary = f.H("DICTIONARY_ACAD_MLINESTYLE");
        ulong namedObjectsDictionary = f.H("DICTIONARY_NAMED_OBJECTS");

        f.Shorts("$TSTACKALIGN", "$TSTACKSIZE");
        string hyperlinkBase = f.Tv("$HYPERLINKBASE");
        f.Texts("$STYLESHEET");
        ulong layoutsDictionary = f.H("DICTIONARY_ACAD_LAYOUT");
        ulong plotSettingsDictionary = f.H("DICTIONARY_ACAD_PLOTSETTINGS");
        ulong plotStylesDictionary = f.H("DICTIONARY_ACAD_PLOTSTYLENAME");
        ulong materialsDictionary = 0;
        ulong colorsDictionary = 0;
        ulong visualStyleDictionary = 0;
        if (r2004Plus)
        {
            materialsDictionary = f.H("DICTIONARY_ACAD_MATERIAL");
            colorsDictionary = f.H("DICTIONARY_ACAD_COLOR");
        }

        if (r2007Plus)
        {
            visualStyleDictionary = f.H("DICTIONARY_ACAD_VISUALSTYLE");
        }

        if (r2013Plus)
        {
            f.SkipH(1); // undocumented
        }

        uint flags = f.Bl();
        short? decodedLineWeight = LayerParser.DecodeEntityLineWeight((byte)(flags & 0x001F));
        short ceLWeight = decodedLineWeight ?? -3;
        f.Record("$CELWEIGHT", ceLWeight);
        f.Record("$ENDCAPS", (short)((flags & 0x0060) >> 5));
        f.Record("$JOINSTYLE", (short)((flags & 0x0180) >> 7));
        f.Record("$LWDISPLAY", (flags & 0x0200) == 0);
        f.Record("$XEDIT", (flags & 0x0400) == 0);
        f.Record("$EXTNAMES", (flags & 0x0800) != 0);
        f.Record("$PSTYLEMODE", (flags & 0x2000) != 0);
        f.Record("$OLESTARTUP", (flags & 0x4000) != 0);
        var insUnits = (DwgInsUnits)f.Bs();
        f.Record("$INSUNITS", insUnits);
        short cePsnType = f.Bs("$CEPSNTYPE");
        if (cePsnType == 3)
        {
            _ = f.H("$CEPSNID"); // present only for plot styles set by object
        }

        string fingerprintGuid = f.Tv("$FINGERPRINTGUID");
        string versionGuid = f.Tv("$VERSIONGUID");
        if (r2004Plus)
        {
            f.Bytes("$SORTENTS", "$INDEXCTL", "$HIDETEXT", "$XCLIPFRAME", "$DIMASSOC", "$HALOGAP");
            f.Shorts("$OBSCUREDCOLOR", "$INTERSECTIONCOLOR");
            f.Bytes("$OBSCUREDLTYPE", "$INTERSECTIONDISPLAY");
            f.Texts("$PROJECTNAME");
        }

        ulong paperSpace = f.H("BLOCK_RECORD_PAPER_SPACE");
        ulong modelSpace = f.H("BLOCK_RECORD_MODEL_SPACE");
        ulong byLayer = f.H("LTYPE_BYLAYER");
        ulong byBlock = f.H("LTYPE_BYBLOCK");
        ulong continuous = f.H("LTYPE_CONTINUOUS");
        if (r2007Plus)
        {
            ReadR2007Tail(f);
        }

        return new DwgHeaderVariables
        {
            DecodedVariables = f.Variables,
            InsUnits = insUnits,
            Measurement = templateMeasurement,
            InsBase = insBase,
            ExtMin = extMin,
            ExtMax = extMax,
            LimMin = limMin,
            LimMax = limMax,
            LimCheck = limCheck,
            PInsBase = pInsBase,
            PExtMin = pExtMin,
            PExtMax = pExtMax,
            PLimMin = pLimMin,
            PLimMax = pLimMax,
            PLimCheck = pLimCheck,
            LUnits = lUnits,
            LUprec = lUprec,
            AUnits = aUnits,
            AUprec = aUprec,
            AngDir = angDir,
            MirrText = mirrText,
            PlineGen = plineGen,
            OrthoMode = orthoMode,
            FillMode = fillMode,
            QTextMode = qTextMode,
            PsLtScale = psltscale,
            PdMode = pdMode,
            PdSize = pdSize,
            LtScale = ltScale,
            TextSize = textSize,
            TraceWid = traceWid,
            SketchInc = sketchInc,
            FilletRad = filletRad,
            ChamferA = chamferA,
            ChamferB = chamferB,
            ChamferC = chamferC,
            Thickness = thickness,
            PlineWid = plineWid,
            CeLtScale = ceLtScale,
            DimScale = dimScale,
            CeColorIndex = ceColorIndex,
            CeTrueColorRgb = ceColorRgb,
            CeColorDecoded = ceColorDecoded,
            CeLWeight = ceLWeight,
            CeLWeightDecoded = decodedLineWeight is not null,
            CreatedUtc = created,
            ModifiedUtc = modified,
            Handseed = handseed,
            MenuName = menuName,
            HyperlinkBase = hyperlinkBase,
            FingerprintGuid = fingerprintGuid,
            VersionGuid = versionGuid,
            Handles = new DwgHeaderHandles
            {
                CurrentLayer = currentLayer,
                CurrentTextStyle = textStyle,
                CurrentLinetype = linetype,
                CurrentMaterial = material,
                CurrentDimStyle = dimStyle,
                CurrentMlineStyle = mlineStyle,
                BlockControl = blockControl,
                LayerControl = layerControl,
                StyleControl = styleControl,
                LinetypeControl = linetypeControl,
                ViewControl = viewControl,
                UcsControl = ucsControl,
                VportControl = vportControl,
                AppIdControl = appIdControl,
                DimStyleControl = dimStyleControl,
                GroupDictionary = groupDictionary,
                MlineStyleDictionary = mlineStyleDictionary,
                NamedObjectsDictionary = namedObjectsDictionary,
                LayoutsDictionary = layoutsDictionary,
                PlotSettingsDictionary = plotSettingsDictionary,
                PlotStylesDictionary = plotStylesDictionary,
                MaterialsDictionary = materialsDictionary,
                ColorsDictionary = colorsDictionary,
                VisualStyleDictionary = visualStyleDictionary,
                PaperSpaceBlockRecord = paperSpace,
                ModelSpaceBlockRecord = modelSpace,
                ByLayerLinetype = byLayer,
                ByBlockLinetype = byBlock,
                ContinuousLinetype = continuous,
            },
        };
    }

    /// <summary>UCS origin and axes, the UCS name, the orthographic reference, view and base, and the six
    /// orthographic origins; laid out the same way for paper (<c>$P</c>) and model space (<c>$</c>).</summary>
    private static void ReadUcs(HeaderFieldReader f, string prefix)
    {
        _ = f.Point3D(prefix + "UCSORG");
        _ = f.Point3D(prefix + "UCSXDIR");
        _ = f.Point3D(prefix + "UCSYDIR");
        _ = f.H(prefix + "UCSNAME");
        _ = f.H(prefix + "UCSORTHOREF");
        _ = f.Bs(prefix + "UCSORTHOVIEW");
        _ = f.H(prefix + "UCSBASE");
        _ = f.Point3D(prefix + "UCSORGTOP");
        _ = f.Point3D(prefix + "UCSORGBOTTOM");
        _ = f.Point3D(prefix + "UCSORGLEFT");
        _ = f.Point3D(prefix + "UCSORGRIGHT");
        _ = f.Point3D(prefix + "UCSORGFRONT");
        _ = f.Point3D(prefix + "UCSORGBACK");
    }

    /// <summary>The variables R2007 added after the standard linetypes: camera, solid history, loft, geographic
    /// location, frames, interference display and shadows.</summary>
    private static void ReadR2007Tail(HeaderFieldReader f)
    {
        f.Bits("$CAMERADISPLAY");
        f.SkipBl(2); // unknown longs
        f.SkipBd(1); // unknown double
        f.Doubles("$STEPSPERSEC", "$STEPSIZE", "$3DDWFPREC", "$LENSLENGTH", "$CAMERAHEIGHT");
        f.Bytes("$SOLIDHIST", "$SHOWHIST");
        f.Doubles("$PSOLWIDTH", "$PSOLHEIGHT", "$LOFTANG1", "$LOFTANG2", "$LOFTMAG1", "$LOFTMAG2");
        f.Shorts("$LOFTPARAM");
        f.Bytes("$LOFTNORMALS");
        f.Doubles("$LATITUDE", "$LONGITUDE", "$NORTHDIRECTION");
        _ = f.Bl("$TIMEZONE");
        f.Bytes("$LIGHTGLYPHDISPLAY", "$TILEMODELIGHTSYNCH", "$DWFFRAME", "$DGNFRAME");
        f.SkipB(1); // unknown
        _ = f.Cmc("$INTERFERECOLOR");
        f.HandleRefs("$INTERFEREOBJVS", "$INTERFEREVPVS", "$DRAGVS");
        f.Bytes("$CSHADOW");
        f.Doubles("$SHADOWPLANELOCATION");
    }

    private static TimeSpan? ToDuration(uint days, uint milliseconds) =>
        days <= MaxDurationDays ? TimeSpan.FromDays(days) + TimeSpan.FromMilliseconds(milliseconds) : null;

    private static DateTime? ToUtc(uint julianDay, uint milliseconds) =>
        SummaryInfoParser.ToDateTimeUtc(julianDay, milliseconds) is long ticks
            ? new DateTime(ticks, DateTimeKind.Utc)
            : null;

    /// <summary>
    /// Reads typed header fields from the data stream, routing strings and handle references to their own
    /// streams from R2007 on.
    /// </summary>
    private sealed class HeaderFieldReader
    {
        private readonly BitReaderMsb _data;
        private readonly BitReaderMsb? _strings;
        private readonly BitReaderMsb? _handles;
        private readonly Encoding _encoding;
        private readonly int _year;

        private HeaderFieldReader(BitReaderMsb data, BitReaderMsb? strings, BitReaderMsb? handles,
            Encoding encoding, int year)
        {
            _data = data;
            _strings = strings;
            _handles = handles;
            _encoding = encoding;
            _year = year;
        }

        public static HeaderFieldReader ForInlineStreams(byte[] data, int year, Encoding encoding) =>
            new(new BitReaderMsb(data), strings: null, handles: null, encoding, year);

        /// <summary>R2007+ framing: a 32-bit size in bits, then the data. The last bit inside that size says
        /// whether a string stream ends just before it; the handle stream starts right after it.</summary>
        public static HeaderFieldReader ForSeparateStreams(byte[] data, int year, Encoding encoding)
        {
            if (data.Length < 8)
            {
                throw new DwgException($"{Section} payload is too short for R2007+ framing.");
            }

            uint sizeInBits = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0, 4));
            long maxBits = (long)data.Length * 8;
            if (sizeInBits < 33 || sizeInBits > maxBits)
            {
                throw new DwgException($"{Section} bit size {sizeInBits} is outside the {maxBits}-bit payload.");
            }

            int flagBit = (int)sizeInBits - 1;
            var probe = new BitReaderMsb(data);
            probe.SeekBit(flagBit);
            BitReaderMsb? strings = null;
            int mainEndBit = flagBit;
            if (probe.ReadBit())
            {
                int stringEndBit = flagBit - 16;
                if (stringEndBit < 32)
                {
                    throw new DwgException($"{Section} string stream length is truncated.");
                }

                probe.SeekBit(stringEndBit);
                int stringBits = probe.ReadRawByte() | (probe.ReadRawByte() << 8);
                if ((stringBits & 0x8000) != 0)
                {
                    stringEndBit -= 16;
                    if (stringEndBit < 32)
                    {
                        throw new DwgException($"{Section} extended string stream length is truncated.");
                    }

                    probe.SeekBit(stringEndBit);
                    int highWord = probe.ReadRawByte() | (probe.ReadRawByte() << 8);
                    stringBits = (highWord << 15) | (stringBits & 0x7FFF);
                }

                int stringStart = stringEndBit - stringBits;
                if (stringStart < 32)
                {
                    throw new DwgException($"{Section} string stream start {stringStart} overlaps the header.");
                }

                mainEndBit = stringStart;
                strings = new BitReaderMsb(data, endBit: stringEndBit);
                strings.SeekBit(stringStart);
            }

            var handles = new BitReaderMsb(data);
            handles.SeekBit((int)sizeInBits);

            var main = new BitReaderMsb(data, endBit: mainEndBit);
            main.SeekBit(32);
            return new HeaderFieldReader(main, strings, handles, encoding, year);
        }

        public Dictionary<string, object> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void Record<T>(string name, T value)
            where T : notnull => Variables.Add(name, value);

        public void RecordIfPresent<T>(string name, T? value)
            where T : struct
        {
            if (value is T present)
            {
                Record(name, present);
            }
        }

        public bool B(string name)
        {
            bool value = _data.ReadBit();
            Record(name, value);
            return value;
        }

        public short Bs() => (short)_data.ReadPackedShort();

        public short Bs(string name)
        {
            short value = Bs();
            Record(name, value);
            return value;
        }

        // A named long is recorded signed: $TIMEZONE is negative west or east of UTC.
        public int Bl(string name)
        {
            int value = unchecked((int)Bl());
            Record(name, value);
            return value;
        }

        public uint Bl() => _data.ReadPackedInt();

        public ulong Bll() => _data.ReadPackedLong();

        public double Bd() => _data.ReadPackedDouble();

        public double Bd(string name)
        {
            double value = Bd();
            Record(name, value);
            return value;
        }

        public DwgPoint3D Point3D(string name)
        {
            var value = new DwgPoint3D(Bd(), Bd(), Bd());
            Record(name, value);
            return value;
        }

        public DwgPoint2D RawPoint2D(string name)
        {
            var value = new DwgPoint2D(_data.ReadRawDouble(), _data.ReadRawDouble());
            Record(name, value);
            return value;
        }

        public string Tv()
        {
            if (_handles is null)
            {
                return _data.ReadCodepageString(_encoding, Section);
            }

            // A header with no strings stores no string stream; every string is then empty. A stream that is
            // present but runs out is truncated, and reading past it throws.
            return _strings is null ? string.Empty : _strings.ReadUtf16String(Section);
        }

        public string Tv(string name)
        {
            string value = Tv();
            Record(name, value);
            return value;
        }

        /// <summary>A handle reference; header references are absolute (hard pointers and owners).</summary>
        public ulong H() => (_handles ?? _data).ReadHandle().Value;

        /// <summary>A named handle reference; a null reference is left out of the named variables.</summary>
        public ulong H(string name)
        {
            ulong value = H();
            if (value != 0)
            {
                Record(name, value);
            }

            return value;
        }

        public ulong HandseedInDataStream() => _data.ReadHandle().Value;

        /// <summary>CMC colour: the index, and from R2004 on the RGB word, a flag byte and optional names.
        /// From R2004 the stored index is 0 and the top byte of the RGB word says what the colour is.</summary>
        public (short Index, uint? TrueColorRgb, bool Decoded) Cmc(string name)
        {
            short index = Bs();
            uint? trueColor = null;
            bool decoded = true;
            if (_year >= 2004)
            {
                uint rgb = Bl();
                byte flag = _data.ReadRawByte();
                if ((flag & 1) != 0)
                {
                    _ = Tv();
                }

                if ((flag & 2) != 0)
                {
                    _ = Tv();
                }

                switch (rgb >> 24)
                {
                    case 0xC0:
                        index = 256; // BYLAYER
                        break;
                    case 0xC1:
                        index = 0; // BYBLOCK
                        break;
                    case 0xC2:
                        // Same fallback index as true-colour layers and entities.
                        index = index == 0 ? (short)7 : index;
                        trueColor = rgb & 0x00FFFFFF;
                        break;
                    case 0xC3:
                        index = (short)(rgb & 0xFF);
                        break;
                    default:
                        // The stored index is unused for an unknown method; it is not a colour.
                        decoded = false;
                        break;
                }
            }

            Record(name, index);
            RecordIfPresent(name + "_RGB", trueColor);
            return (index, trueColor, decoded);
        }

        public void Bits(params string[] names)
        {
            foreach (string name in names)
            {
                _ = B(name);
            }
        }

        public void Shorts(params string[] names)
        {
            foreach (string name in names)
            {
                _ = Bs(name);
            }
        }

        public void Doubles(params string[] names)
        {
            foreach (string name in names)
            {
                _ = Bd(name);
            }
        }

        public void Bytes(params string[] names)
        {
            foreach (string name in names)
            {
                Record(name, _data.ReadRawByte());
            }
        }

        public void Texts(params string[] names)
        {
            foreach (string name in names)
            {
                _ = Tv(name);
            }
        }

        public void HandleRefs(params string[] names)
        {
            foreach (string name in names)
            {
                _ = H(name);
            }
        }

        public void SkipB(int count)
        {
            for (int i = 0; i < count; i++)
            {
                _ = _data.ReadBit();
            }
        }

        public void SkipBl(int count)
        {
            for (int i = 0; i < count; i++)
            {
                _ = Bl();
            }
        }

        public void SkipBd(int count)
        {
            for (int i = 0; i < count; i++)
            {
                _ = Bd();
            }
        }

        public void SkipTv(int count)
        {
            for (int i = 0; i < count; i++)
            {
                _ = Tv();
            }
        }

        public void SkipH(int count)
        {
            for (int i = 0; i < count; i++)
            {
                _ = H();
            }
        }
    }
}

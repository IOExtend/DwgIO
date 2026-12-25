using System.Buffers.Binary;
using System.Text;
using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// Parses the <c>AcDb:Header</c> section into <see cref="DwgHeaderVariables"/>.
/// </summary>
/// <remarks>
/// Fields are read in the documented order (ODA specification, header variables section) up to the
/// <c>*PAPER_SPACE</c>/<c>*MODEL_SPACE</c> block records and the three standard linetypes; the R2007+
/// tail after them is not read. R2004 keeps strings and handles inline in the data stream. From R2007 on,
/// strings live in a string stream at the end of the data and handles (except <c>$HANDSEED</c>) in a
/// handle stream that follows the data's size in bits.
/// </remarks>
internal static class HeaderParser
{
    private const int FlagCeLWeightMask = 0x001F;
    private const short DefaultCeLWeightRaw = 31;
    private const string Section = "AcDb:Header";

    private static ReadOnlySpan<byte> StartSentinel =>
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
            _ = f.Bll(); // REQUIREDVERSIONS
        }

        f.SkipBd(4); // unknown doubles
        f.SkipTv(4); // unknown strings
        f.SkipBl(2); // unknown longs
        if (!r2004Plus)
        {
            f.SkipH(1); // current viewport entity header
        }

        // DIMASO, DIMSHO, PLINEGEN, ORTHOMODE, REGENMODE, FILLMODE, QTEXTMODE, PSLTSCALE.
        f.SkipB(2); // DIMASO, DIMSHO
        bool plineGen = f.B();
        bool orthoMode = f.B();
        f.SkipB(1); // REGENMODE
        bool fillMode = f.B();
        bool qTextMode = f.B();
        bool psltscale = f.B();
        bool limCheck = f.B();
        if (r2004Plus)
        {
            f.SkipB(1); // undocumented
        }

        // USRTIMER, SKPOLY, ANGDIR, SPLFRAME, MIRRTEXT, WORLDVIEW, TILEMODE.
        f.SkipB(2); // USRTIMER, SKPOLY
        bool angDir = f.B();
        f.SkipB(1); // SPLFRAME
        bool mirrText = f.B();
        f.SkipB(2); // WORLDVIEW, TILEMODE
        bool pLimCheck = f.B();
        f.SkipB(3); // VISRETAIN, DISPSILH, PELLIPSE

        f.SkipBs(2); // PROXYGRAPHICS, TREEDEPTH
        short lUnits = f.Bs();
        short lUprec = f.Bs();
        short aUnits = f.Bs();
        short aUprec = f.Bs();
        f.SkipBs(1); // ATTMODE
        short pdMode = f.Bs();
        if (r2004Plus)
        {
            f.SkipBl(3); // unknown longs
        }

        f.SkipBs(5); // USERI1..5
        // SPLINESEGS, SURFU, SURFV, SURFTYPE, SURFTAB1, SURFTAB2, SPLINETYPE, SHADEDGE, SHADEDIF,
        // UNITMODE, MAXACTVP, ISOLINES, CMLJUST, TEXTQLTY.
        f.SkipBs(14);

        double ltScale = f.Bd();
        double textSize = f.Bd();
        double traceWid = f.Bd();
        double sketchInc = f.Bd();
        double filletRad = f.Bd();
        double thickness = f.Bd();
        f.SkipBd(1); // ANGBASE
        double pdSize = f.Bd();
        double plineWid = f.Bd();
        f.SkipBd(5); // USERR1..5
        double chamferA = f.Bd();
        double chamferB = f.Bd();
        double chamferC = f.Bd();
        f.SkipBd(1); // CHAMFERD (angle)
        f.SkipBd(2); // FACETRES, CMLSCALE
        double ceLtScale = f.Bd();

        string menuName = f.Tv();
        uint tdCreateDay = f.Bl();
        uint tdCreateMs = f.Bl();
        uint tdUpdateDay = f.Bl();
        uint tdUpdateMs = f.Bl();
        if (r2004Plus)
        {
            f.SkipBl(3); // unknown longs
        }

        f.SkipBl(4); // TDINDWG, TDUSRTIMER (days and milliseconds each)
        short ceColorIndex = f.CmcIndex();

        // HANDSEED stays in the data stream in every release, unlike the handle references below.
        ulong handseed = f.HandseedInDataStream();
        ulong currentLayer = f.H();
        ulong textStyle = f.H();
        ulong linetype = f.H();
        ulong material = r2007Plus ? f.H() : 0;
        ulong dimStyle = f.H();
        ulong mlineStyle = f.H();
        f.SkipBd(1); // PSVPSCALE

        // Paper space.
        var pInsBase = f.Point3D();
        var pExtMin = f.Point3D();
        var pExtMax = f.Point3D();
        var pLimMin = f.RawPoint2D();
        var pLimMax = f.RawPoint2D();
        f.SkipBd(1); // PELEVATION
        SkipUcs(f);

        // Model space.
        var insBase = f.Point3D();
        var extMin = f.Point3D();
        var extMax = f.Point3D();
        var limMin = f.RawPoint2D();
        var limMax = f.RawPoint2D();
        f.SkipBd(1); // ELEVATION
        SkipUcs(f);

        f.SkipTv(2); // DIMPOST, DIMAPOST
        double dimScale = f.Bd();
        f.SkipBd(8); // DIMASZ, DIMEXO, DIMDLI, DIMEXE, DIMRND, DIMDLE, DIMTP, DIMTM
        if (r2007Plus)
        {
            f.SkipBd(2); // DIMFXL, DIMJOGANG
            f.SkipBs(1); // DIMTFILL
            _ = f.CmcIndex(); // DIMTFILLCLR
        }

        f.SkipB(6); // DIMTOL, DIMLIM, DIMTIH, DIMTOH, DIMSE1, DIMSE2
        f.SkipBs(3); // DIMTAD, DIMZIN, DIMAZIN
        if (r2007Plus)
        {
            f.SkipBs(1); // DIMARCSYM
        }

        f.SkipBd(8); // DIMTXT, DIMCEN, DIMTSZ, DIMALTF, DIMLFAC, DIMTVP, DIMTFAC, DIMGAP
        f.SkipBd(1); // DIMALTRND
        f.SkipB(1); // DIMALT
        f.SkipBs(1); // DIMALTD
        f.SkipB(4); // DIMTOFL, DIMSAH, DIMTIX, DIMSOXD
        for (int i = 0; i < 3; i++)
        {
            _ = f.CmcIndex(); // DIMCLRD, DIMCLRE, DIMCLRT
        }

        // DIMADEC, DIMDEC, DIMTDEC, DIMALTU, DIMALTTD, DIMAUNIT, DIMFRAC, DIMLUNIT, DIMDSEP, DIMTMOVE, DIMJUST.
        f.SkipBs(11);
        f.SkipB(2); // DIMSD1, DIMSD2
        f.SkipBs(4); // DIMTOLJ, DIMTZIN, DIMALTZ, DIMALTTZ
        f.SkipB(1); // DIMUPT
        f.SkipBs(1); // DIMATFIT
        if (r2007Plus)
        {
            f.SkipB(1); // DIMFXLON
        }

        if (r2010Plus)
        {
            f.SkipB(1); // DIMTXTDIRECTION
            f.SkipBd(1); // DIMALTMZF
            f.SkipTv(1); // DIMALTMZS
            f.SkipBd(1); // DIMMZF
            f.SkipTv(1); // DIMMZS
        }

        f.SkipH(5); // DIMTXSTY, DIMLDRBLK, DIMBLK, DIMBLK1, DIMBLK2
        if (r2007Plus)
        {
            f.SkipH(3); // DIMLTYPE, DIMLTEX1, DIMLTEX2
        }

        f.SkipBs(2); // DIMLWD, DIMLWE

        ulong blockControl = f.H();
        ulong layerControl = f.H();
        ulong styleControl = f.H();
        ulong linetypeControl = f.H();
        ulong viewControl = f.H();
        ulong ucsControl = f.H();
        ulong vportControl = f.H();
        ulong appIdControl = f.H();
        ulong dimStyleControl = f.H();
        if (!r2004Plus)
        {
            f.SkipH(1); // viewport entity header control (R13-R2000)
        }

        ulong groupDictionary = f.H();
        ulong mlineStyleDictionary = f.H();
        ulong namedObjectsDictionary = f.H();

        f.SkipBs(2); // TSTACKALIGN, TSTACKSIZE
        string hyperlinkBase = f.Tv();
        f.SkipTv(1); // STYLESHEET
        ulong layoutsDictionary = f.H();
        ulong plotSettingsDictionary = f.H();
        ulong plotStylesDictionary = f.H();
        ulong materialsDictionary = 0;
        ulong colorsDictionary = 0;
        ulong visualStyleDictionary = 0;
        if (r2004Plus)
        {
            materialsDictionary = f.H();
            colorsDictionary = f.H();
        }

        if (r2007Plus)
        {
            visualStyleDictionary = f.H();
        }

        if (r2013Plus)
        {
            f.SkipH(1); // undocumented
        }

        uint flags = f.Bl();
        short ceLWeight = DecodeLineWeight((int)(flags & FlagCeLWeightMask));
        var insUnits = (DwgInsUnits)f.Bs();
        short cePsnType = f.Bs();
        if (cePsnType == 3)
        {
            f.SkipH(1); // CPSNID, present only for plot styles set by object
        }

        string fingerprintGuid = f.Tv();
        string versionGuid = f.Tv();
        if (r2004Plus)
        {
            f.SkipRc(6); // SORTENTS, INDEXCTL, HIDETEXT, XCLIPFRAME, DIMASSOC, HALOGAP
            f.SkipBs(2); // OBSCUREDCOLOR, INTERSECTIONCOLOR
            f.SkipRc(2); // OBSCUREDLTYPE, INTERSECTIONDISPLAY
            f.SkipTv(1); // PROJECTNAME
        }

        ulong paperSpace = f.H();
        ulong modelSpace = f.H();
        ulong byLayer = f.H();
        ulong byBlock = f.H();
        ulong continuous = f.H();

        return new DwgHeaderVariables
        {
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
            CeLWeight = ceLWeight,
            CreatedUtc = ToUtc(tdCreateDay, tdCreateMs),
            ModifiedUtc = ToUtc(tdUpdateDay, tdUpdateMs),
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
    /// orthographic origins; laid out the same way for paper and model space.</summary>
    private static void SkipUcs(HeaderFieldReader f)
    {
        f.SkipBd(9); // UCSORG, UCSXDIR, UCSYDIR
        f.SkipH(1); // UCSNAME
        f.SkipH(1); // UCSORTHOREF
        f.SkipBs(1); // UCSORTHOVIEW
        f.SkipH(1); // UCSBASE
        f.SkipBd(18); // TOP, BOTTOM, LEFT, RIGHT, FRONT, BACK origins
    }

    private static short DecodeLineWeight(int encoded) => encoded switch
    {
        29 => -3, // DEFAULT
        30 => -2, // BYBLOCK
        DefaultCeLWeightRaw => -1, // BYLAYER
        _ => (short)encoded,
    };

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

        public bool B() => _data.ReadBit();

        public short Bs() => (short)_data.ReadPackedShort();

        public uint Bl() => _data.ReadPackedInt();

        public ulong Bll() => _data.ReadPackedLong();

        public double Bd() => _data.ReadPackedDouble();

        public DwgPoint3D Point3D() => new(Bd(), Bd(), Bd());

        public DwgPoint2D RawPoint2D() => new(_data.ReadRawDouble(), _data.ReadRawDouble());

        public string Tv()
        {
            if (_handles is null)
            {
                return _data.ReadCodepageString(_encoding, Section);
            }

            // A header with no strings stores no string stream; every string is then empty.
            if (_strings is null || _strings.RemainingBits == 0)
            {
                return string.Empty;
            }

            return _strings.ReadUtf16String(Section);
        }

        /// <summary>A handle reference; header references are absolute (hard pointers and owners).</summary>
        public ulong H() => (_handles ?? _data).ReadHandle().Value;

        public ulong HandseedInDataStream() => _data.ReadHandle().Value;

        /// <summary>CMC colour: the index, and from R2004 on the RGB word, a flag byte and optional names.</summary>
        public short CmcIndex()
        {
            short index = Bs();
            if (_year >= 2004)
            {
                _ = Bl();
                byte flag = _data.ReadRawByte();
                if ((flag & 1) != 0)
                {
                    _ = Tv();
                }

                if ((flag & 2) != 0)
                {
                    _ = Tv();
                }
            }

            return index;
        }

        public void SkipB(int count)
        {
            for (int i = 0; i < count; i++)
            {
                _ = _data.ReadBit();
            }
        }

        public void SkipBs(int count)
        {
            for (int i = 0; i < count; i++)
            {
                _ = Bs();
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

        public void SkipRc(int count)
        {
            for (int i = 0; i < count; i++)
            {
                _ = _data.ReadRawByte();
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

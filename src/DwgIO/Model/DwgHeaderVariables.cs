using System.Collections.ObjectModel;

namespace DwgIO.Model;

/// <summary>
/// Drawing insertion units (<c>$INSUNITS</c>), used to scale blocks, xrefs and scene exports to physical units.
/// </summary>
public enum DwgInsUnits : ushort
{
    /// <summary>Unspecified / unitless (0).</summary>
    Unitless = 0,

    /// <summary>Inches (1).</summary>
    Inches = 1,

    /// <summary>Feet (2).</summary>
    Feet = 2,

    /// <summary>Miles (3).</summary>
    Miles = 3,

    /// <summary>Millimetres (4).</summary>
    Millimeters = 4,

    /// <summary>Centimetres (5).</summary>
    Centimeters = 5,

    /// <summary>Metres (6).</summary>
    Meters = 6,

    /// <summary>Kilometres (7).</summary>
    Kilometers = 7,

    /// <summary>Microinches (8).</summary>
    Microinches = 8,

    /// <summary>Mils (9).</summary>
    Mils = 9,

    /// <summary>Yards (10).</summary>
    Yards = 10,

    /// <summary>Angstroms (11).</summary>
    Angstroms = 11,

    /// <summary>Nanometres (12).</summary>
    Nanometers = 12,

    /// <summary>Micrometres / microns (13).</summary>
    Microns = 13,

    /// <summary>Decimetres (14).</summary>
    Decimeters = 14,

    /// <summary>Decametres (15).</summary>
    Decameters = 15,

    /// <summary>Hectometres (16).</summary>
    Hectometers = 16,

    /// <summary>Gigametres (17).</summary>
    Gigameters = 17,

    /// <summary>Astronomical units (18).</summary>
    AstronomicalUnits = 18,

    /// <summary>Light years (19).</summary>
    LightYears = 19,

    /// <summary>Parsecs (20).</summary>
    Parsecs = 20,

    /// <summary>US Survey Feet (21).</summary>
    UsSurveyFeet = 21,

    /// <summary>US Survey Inches (22).</summary>
    UsSurveyInches = 22,

    /// <summary>US Survey Yards (23).</summary>
    UsSurveyYards = 23,

    /// <summary>US Survey Miles (24).</summary>
    UsSurveyMiles = 24,
}

/// <summary>A 2D Cartesian point in drawing coordinates.</summary>
/// <param name="X">X coordinate.</param>
/// <param name="Y">Y coordinate.</param>
public readonly record struct DwgPoint2D(double X, double Y);

/// <summary>A 3D Cartesian point in drawing coordinates.</summary>
/// <param name="X">X coordinate.</param>
/// <param name="Y">Y coordinate.</param>
/// <param name="Z">Z coordinate.</param>
public readonly record struct DwgPoint3D(double X, double Y, double Z);

/// <summary>
/// Core drawing system variables decoded from the <c>AcDb:Header</c> section. <see cref="Variables"/> holds
/// these and the remaining header variables by name.
/// </summary>
public sealed class DwgHeaderVariables
{
    private ReadOnlyDictionary<string, object>? _variables;

    /// <summary>
    /// Every header variable as a name-to-value map with case-insensitive keys. Keys are the system variable
    /// names with a leading <c>$</c> (<c>$LTSCALE</c>); the table control objects, root dictionaries, layout
    /// block records and standard linetypes have no variable name and use names such as <c>LAYER_CONTROL</c>,
    /// <c>DICTIONARY_ACAD_LAYOUT</c>, <c>BLOCK_RECORD_MODEL_SPACE</c> and <c>LTYPE_BYLAYER</c>.
    /// </summary>
    /// <remarks>
    /// A value is a <see cref="bool"/>, <see cref="byte"/>, <see cref="short"/>, <see cref="int"/>,
    /// <see cref="long"/>, <see cref="double"/>, <see cref="string"/>, <see cref="DwgPoint2D"/>,
    /// <see cref="DwgPoint3D"/>, <see cref="DateTime"/> (UTC), <see cref="TimeSpan"/>,
    /// <see cref="DwgInsUnits"/> or, for a handle, <see cref="ulong"/>. A variable with a property on this
    /// type or on <see cref="Handles"/> has the same value in both. Colours are ACI indexes; a true colour
    /// adds a <c>_RGB</c> entry (<c>$CECOLOR_RGB</c>, <see cref="uint"/> 0xRRGGBB). Variables that the release
    /// does not store, null handle references and invalid times are left out.
    /// </remarks>
    public IReadOnlyDictionary<string, object> Variables => _variables ??= BuildVariables();

    /// <summary>The variables as the reader decoded them, including those without a property.</summary>
    internal IReadOnlyDictionary<string, object> DecodedVariables { get; init; } =
        ReadOnlyDictionary<string, object>.Empty;

    /// <summary>Default block and xref insertion units (<c>$INSUNITS</c>).</summary>
    public DwgInsUnits InsUnits { get; init; }

    /// <summary>
    /// Drawing measurement system (<c>$MEASUREMENT</c>, mirrored from <c>AcDb:Template</c> when present):
    /// <c>0</c> = English (imperial), <c>1</c> = metric.
    /// </summary>
    public int? Measurement { get; init; }

    /// <summary>True when <see cref="Measurement"/> indicates metric units.</summary>
    public bool? IsMetric => Measurement is int m ? m != 0 : null;

    /// <summary>Model-space insertion base point (<c>$INSBASE</c>).</summary>
    public DwgPoint3D InsBase { get; init; }

    /// <summary>Minimum X, Y, Z extents of model space (<c>$EXTMIN</c>).</summary>
    public DwgPoint3D ExtMin { get; init; }

    /// <summary>Maximum X, Y, Z extents of model space (<c>$EXTMAX</c>).</summary>
    public DwgPoint3D ExtMax { get; init; }

    /// <summary>Lower-left model-space limits (<c>$LIMMIN</c>).</summary>
    public DwgPoint2D LimMin { get; init; }

    /// <summary>Upper-right model-space limits (<c>$LIMMAX</c>).</summary>
    public DwgPoint2D LimMax { get; init; }

    /// <summary>Whether model-space limits checking is enabled (<c>$LIMCHECK</c>).</summary>
    public bool LimCheck { get; init; }

    /// <summary>Paper-space insertion base point (<c>$PINSBASE</c>).</summary>
    public DwgPoint3D PInsBase { get; init; }

    /// <summary>Minimum X, Y, Z extents of paper space (<c>$PEXTMIN</c>).</summary>
    public DwgPoint3D PExtMin { get; init; }

    /// <summary>Maximum X, Y, Z extents of paper space (<c>$PEXTMAX</c>).</summary>
    public DwgPoint3D PExtMax { get; init; }

    /// <summary>Lower-left paper-space limits (<c>$PLIMMIN</c>).</summary>
    public DwgPoint2D PLimMin { get; init; }

    /// <summary>Upper-right paper-space limits (<c>$PLIMMAX</c>).</summary>
    public DwgPoint2D PLimMax { get; init; }

    /// <summary>Whether paper-space limits checking is enabled (<c>$PLIMCHECK</c>).</summary>
    public bool PLimCheck { get; init; }

    /// <summary>Linear display units format (<c>$LUNITS</c>: 1=Scientific, 2=Decimal, 3=Engineering, 4=Architectural, 5=Fractional).</summary>
    public short LUnits { get; init; }

    /// <summary>Linear display decimal precision (<c>$LUPREC</c>).</summary>
    public short LUprec { get; init; }

    /// <summary>Angular display units format (<c>$AUNITS</c>: 0=DecimalDegrees, 1=DMS, 2=Grads, 3=Radians, 4=Surveyor).</summary>
    public short AUnits { get; init; }

    /// <summary>Angular display decimal precision (<c>$AUPREC</c>).</summary>
    public short AUprec { get; init; }

    /// <summary>Clockwise angle input/display direction (<c>$ANGDIR</c>); false is counterclockwise.</summary>
    public bool AngDir { get; init; }

    /// <summary>Whether the mirror command mirrors text (<c>$MIRRTEXT</c>).</summary>
    public bool MirrText { get; init; }

    /// <summary>Whether newly created polylines generate linetypes continuously (<c>$PLINEGEN</c>).</summary>
    public bool PlineGen { get; init; }

    /// <summary>Whether orthogonal cursor movement is enabled (<c>$ORTHOMODE</c>).</summary>
    public bool OrthoMode { get; init; }

    /// <summary>Drawing fill display setting (<c>$FILLMODE</c>).</summary>
    public bool FillMode { get; init; }

    /// <summary>Quick text display setting (<c>$QTEXTMODE</c>).</summary>
    public bool QTextMode { get; init; }

    /// <summary>Stored paper-space linetype scaling flag (<c>$PSLTSCALE</c>); individual layout values are not decoded here.</summary>
    public bool PsLtScale { get; init; }

    /// <summary>Point display style (<c>$PDMODE</c>).</summary>
    public short PdMode { get; init; }

    /// <summary>Point display size (<c>$PDSIZE</c>).</summary>
    public double PdSize { get; init; }

    /// <summary>Global linetype scale (<c>$LTSCALE</c>).</summary>
    public double LtScale { get; init; }

    /// <summary>Default text height (<c>$TEXTSIZE</c>).</summary>
    public double TextSize { get; init; }

    /// <summary>Default TRACE width (<c>$TRACEWID</c>), in drawing units, or null when not supplied.</summary>
    public double? TraceWid { get; init; }

    /// <summary>Sketch record increment (<c>$SKETCHINC</c>), in drawing units, or null when not supplied.</summary>
    public double? SketchInc { get; init; }

    /// <summary>Current fillet radius (<c>$FILLETRAD</c>), in drawing units, or null when not supplied.</summary>
    public double? FilletRad { get; init; }

    /// <summary>First chamfer distance (<c>$CHAMFERA</c>), in drawing units, or null when not supplied.</summary>
    public double? ChamferA { get; init; }

    /// <summary>Second chamfer distance (<c>$CHAMFERB</c>), in drawing units, or null when not supplied.</summary>
    public double? ChamferB { get; init; }

    /// <summary>Chamfer length for the angle method (<c>$CHAMFERC</c>), in drawing units, or null when not supplied.</summary>
    public double? ChamferC { get; init; }

    /// <summary>Signed current drawing thickness (<c>$THICKNESS</c>), in drawing units.</summary>
    public double Thickness { get; init; }

    /// <summary>Default polyline width (<c>$PLINEWID</c>), in drawing units.</summary>
    public double PlineWid { get; init; }

    /// <summary>Current entity linetype scale (<c>$CELTSCALE</c>).</summary>
    public double CeLtScale { get; init; }

    /// <summary>Global dimension scale (<c>$DIMSCALE</c>).</summary>
    public double DimScale { get; init; }

    /// <summary>Current entity ACI colour index (<c>$CECOLOR</c>; 0=BYBLOCK, 256=BYLAYER).</summary>
    public short CeColorIndex { get; init; }

    /// <summary>Current entity true colour as 0xRRGGBB, or null when <c>$CECOLOR</c> is not a true colour.</summary>
    public uint? CeTrueColorRgb { get; init; }

    /// <summary>False when the stored <c>$CECOLOR</c> colour method is not recognized; <see cref="CeColorIndex"/>
    /// then holds an index the file does not store, so it must not be written as the current colour.</summary>
    internal bool CeColorDecoded { get; init; } = true;

    /// <summary>Current entity lineweight (<c>$CELWEIGHT</c>) in hundredths of a millimetre;
    /// -1=BYLAYER, -2=BYBLOCK, -3=DEFAULT.</summary>
    public short CeLWeight { get; init; }

    /// <summary>False when the stored lineweight code is reserved and did not decode; <see cref="CeLWeight"/> then
    /// holds the DEFAULT fallback that the file does not store.</summary>
    internal bool CeLWeightDecoded { get; init; } = true;

    /// <summary>Drawing creation timestamp in UTC (<c>$TDCREATE</c>), when valid.</summary>
    public DateTime? CreatedUtc { get; init; }

    /// <summary>Drawing last-update timestamp in UTC (<c>$TDUPDATE</c>), when valid.</summary>
    public DateTime? ModifiedUtc { get; init; }

    /// <summary>Next available handle seed recorded in the header (<c>$HANDSEED</c>).</summary>
    public ulong Handseed { get; init; }

    /// <summary>Menu file name (<c>$MENUNAME</c>).</summary>
    public string MenuName { get; init; } = "";

    /// <summary>Base address for relative hyperlinks (<c>$HYPERLINKBASE</c>).</summary>
    public string HyperlinkBase { get; init; } = "";

    /// <summary>Unique drawing fingerprint GUID (<c>$FINGERPRINTGUID</c>).</summary>
    public string FingerprintGuid { get; init; } = "";

    /// <summary>Drawing version GUID (<c>$VERSIONGUID</c>).</summary>
    public string VersionGuid { get; init; } = "";

    /// <summary>Handles of the table controls, dictionaries, layout block records and current settings the
    /// header refers to.</summary>
    public DwgHeaderHandles Handles { get; init; } = new();

    /// <summary>
    /// Attempts to map <see cref="InsUnits"/> to a scene length unit symbol (<c>mm</c>, <c>cm</c>, <c>m</c>, <c>ft</c>, or <c>in</c>).
    /// </summary>
    /// <param name="unit">Set to the unit symbol when <see cref="InsUnits"/> is one of the directly supported scene units.</param>
    /// <returns><see langword="true"/> when <see cref="InsUnits"/> maps to a supported scene unit; otherwise <see langword="false"/>.</returns>
    public bool TryGetSceneUnit(out string unit)
    {
        unit = InsUnits switch
        {
            DwgInsUnits.Millimeters => "mm",
            DwgInsUnits.Centimeters => "cm",
            DwgInsUnits.Meters => "m",
            DwgInsUnits.Feet => "ft",
            DwgInsUnits.Inches => "in",
            _ => "",
        };
        return unit.Length > 0;
    }

    // The properties are written over the decoded values, so an object built in code is consistent too.
    private ReadOnlyDictionary<string, object> BuildVariables()
    {
        var map = new Dictionary<string, object>(DecodedVariables, StringComparer.OrdinalIgnoreCase);
        Set(map, "$INSUNITS", InsUnits);
        Set(map, "$MEASUREMENT", Measurement);
        Set(map, "$INSBASE", InsBase);
        Set(map, "$EXTMIN", ExtMin);
        Set(map, "$EXTMAX", ExtMax);
        Set(map, "$LIMMIN", LimMin);
        Set(map, "$LIMMAX", LimMax);
        Set(map, "$LIMCHECK", LimCheck);
        Set(map, "$PINSBASE", PInsBase);
        Set(map, "$PEXTMIN", PExtMin);
        Set(map, "$PEXTMAX", PExtMax);
        Set(map, "$PLIMMIN", PLimMin);
        Set(map, "$PLIMMAX", PLimMax);
        Set(map, "$PLIMCHECK", PLimCheck);
        Set(map, "$LUNITS", LUnits);
        Set(map, "$LUPREC", LUprec);
        Set(map, "$AUNITS", AUnits);
        Set(map, "$AUPREC", AUprec);
        Set(map, "$ANGDIR", AngDir);
        Set(map, "$MIRRTEXT", MirrText);
        Set(map, "$PLINEGEN", PlineGen);
        Set(map, "$ORTHOMODE", OrthoMode);
        Set(map, "$FILLMODE", FillMode);
        Set(map, "$QTEXTMODE", QTextMode);
        Set(map, "$PSLTSCALE", PsLtScale);
        Set(map, "$PDMODE", PdMode);
        Set(map, "$PDSIZE", PdSize);
        Set(map, "$LTSCALE", LtScale);
        Set(map, "$TEXTSIZE", TextSize);
        Set(map, "$TRACEWID", TraceWid);
        Set(map, "$SKETCHINC", SketchInc);
        Set(map, "$FILLETRAD", FilletRad);
        Set(map, "$CHAMFERA", ChamferA);
        Set(map, "$CHAMFERB", ChamferB);
        Set(map, "$CHAMFERC", ChamferC);
        Set(map, "$THICKNESS", Thickness);
        Set(map, "$PLINEWID", PlineWid);
        Set(map, "$CELTSCALE", CeLtScale);
        Set(map, "$DIMSCALE", DimScale);
        Set(map, "$CECOLOR", CeColorIndex);
        Set(map, "$CECOLOR_RGB", CeTrueColorRgb);
        Set(map, "$CELWEIGHT", CeLWeight);
        Set(map, "$TDCREATE", CreatedUtc);
        Set(map, "$TDUPDATE", ModifiedUtc);
        Set(map, "$HANDSEED", Handseed);
        Set(map, "$MENUNAME", MenuName);
        Set(map, "$HYPERLINKBASE", HyperlinkBase);
        Set(map, "$FINGERPRINTGUID", FingerprintGuid);
        Set(map, "$VERSIONGUID", VersionGuid);

        SetHandle(map, "$CLAYER", Handles.CurrentLayer);
        SetHandle(map, "$TEXTSTYLE", Handles.CurrentTextStyle);
        SetHandle(map, "$CELTYPE", Handles.CurrentLinetype);
        SetHandle(map, "$CMATERIAL", Handles.CurrentMaterial);
        SetHandle(map, "$DIMSTYLE", Handles.CurrentDimStyle);
        SetHandle(map, "$CMLSTYLE", Handles.CurrentMlineStyle);
        SetHandle(map, "BLOCK_CONTROL", Handles.BlockControl);
        SetHandle(map, "LAYER_CONTROL", Handles.LayerControl);
        SetHandle(map, "STYLE_CONTROL", Handles.StyleControl);
        SetHandle(map, "LTYPE_CONTROL", Handles.LinetypeControl);
        SetHandle(map, "VIEW_CONTROL", Handles.ViewControl);
        SetHandle(map, "UCS_CONTROL", Handles.UcsControl);
        SetHandle(map, "VPORT_CONTROL", Handles.VportControl);
        SetHandle(map, "APPID_CONTROL", Handles.AppIdControl);
        SetHandle(map, "DIMSTYLE_CONTROL", Handles.DimStyleControl);
        SetHandle(map, "DICTIONARY_ACAD_GROUP", Handles.GroupDictionary);
        SetHandle(map, "DICTIONARY_ACAD_MLINESTYLE", Handles.MlineStyleDictionary);
        SetHandle(map, "DICTIONARY_NAMED_OBJECTS", Handles.NamedObjectsDictionary);
        SetHandle(map, "DICTIONARY_ACAD_LAYOUT", Handles.LayoutsDictionary);
        SetHandle(map, "DICTIONARY_ACAD_PLOTSETTINGS", Handles.PlotSettingsDictionary);
        SetHandle(map, "DICTIONARY_ACAD_PLOTSTYLENAME", Handles.PlotStylesDictionary);
        SetHandle(map, "DICTIONARY_ACAD_MATERIAL", Handles.MaterialsDictionary);
        SetHandle(map, "DICTIONARY_ACAD_COLOR", Handles.ColorsDictionary);
        SetHandle(map, "DICTIONARY_ACAD_VISUALSTYLE", Handles.VisualStyleDictionary);
        SetHandle(map, "BLOCK_RECORD_PAPER_SPACE", Handles.PaperSpaceBlockRecord);
        SetHandle(map, "BLOCK_RECORD_MODEL_SPACE", Handles.ModelSpaceBlockRecord);
        SetHandle(map, "LTYPE_BYLAYER", Handles.ByLayerLinetype);
        SetHandle(map, "LTYPE_BYBLOCK", Handles.ByBlockLinetype);
        SetHandle(map, "LTYPE_CONTINUOUS", Handles.ContinuousLinetype);
        return new ReadOnlyDictionary<string, object>(map);
    }

    private static void Set(Dictionary<string, object> map, string name, object? value)
    {
        if (value is null)
        {
            map.Remove(name);
        }
        else
        {
            map[name] = value;
        }
    }

    private static void SetHandle(Dictionary<string, object> map, string name, ulong handle) =>
        Set(map, name, handle == 0 ? null : handle);
}

/// <summary>
/// Object handles stored in <c>AcDb:Header</c>. A value of <c>0</c> means the drawing stores a null reference
/// or the release does not store the reference.
/// </summary>
public sealed class DwgHeaderHandles
{
    /// <summary>Current layer (<c>$CLAYER</c>).</summary>
    public ulong CurrentLayer { get; init; }

    /// <summary>Current text style (<c>$TEXTSTYLE</c>).</summary>
    public ulong CurrentTextStyle { get; init; }

    /// <summary>Current entity linetype (<c>$CELTYPE</c>).</summary>
    public ulong CurrentLinetype { get; init; }

    /// <summary>Current material (<c>$CMATERIAL</c>; R2007 and later).</summary>
    public ulong CurrentMaterial { get; init; }

    /// <summary>Current dimension style (<c>$DIMSTYLE</c>).</summary>
    public ulong CurrentDimStyle { get; init; }

    /// <summary>Current multiline style (<c>$CMLSTYLE</c>).</summary>
    public ulong CurrentMlineStyle { get; init; }

    /// <summary>BLOCK_CONTROL object, which owns the block records.</summary>
    public ulong BlockControl { get; init; }

    /// <summary>LAYER_CONTROL object.</summary>
    public ulong LayerControl { get; init; }

    /// <summary>STYLE_CONTROL object (text styles).</summary>
    public ulong StyleControl { get; init; }

    /// <summary>LTYPE_CONTROL object.</summary>
    public ulong LinetypeControl { get; init; }

    /// <summary>VIEW_CONTROL object.</summary>
    public ulong ViewControl { get; init; }

    /// <summary>UCS_CONTROL object.</summary>
    public ulong UcsControl { get; init; }

    /// <summary>VPORT_CONTROL object.</summary>
    public ulong VportControl { get; init; }

    /// <summary>APPID_CONTROL object.</summary>
    public ulong AppIdControl { get; init; }

    /// <summary>DIMSTYLE_CONTROL object.</summary>
    public ulong DimStyleControl { get; init; }

    /// <summary><c>ACAD_GROUP</c> dictionary.</summary>
    public ulong GroupDictionary { get; init; }

    /// <summary><c>ACAD_MLINESTYLE</c> dictionary.</summary>
    public ulong MlineStyleDictionary { get; init; }

    /// <summary>Named object dictionary (the root dictionary).</summary>
    public ulong NamedObjectsDictionary { get; init; }

    /// <summary><c>ACAD_LAYOUT</c> dictionary.</summary>
    public ulong LayoutsDictionary { get; init; }

    /// <summary><c>ACAD_PLOTSETTINGS</c> dictionary.</summary>
    public ulong PlotSettingsDictionary { get; init; }

    /// <summary><c>ACAD_PLOTSTYLENAME</c> dictionary.</summary>
    public ulong PlotStylesDictionary { get; init; }

    /// <summary><c>ACAD_MATERIAL</c> dictionary (R2004 and later).</summary>
    public ulong MaterialsDictionary { get; init; }

    /// <summary><c>ACAD_COLOR</c> dictionary (R2004 and later).</summary>
    public ulong ColorsDictionary { get; init; }

    /// <summary><c>ACAD_VISUALSTYLE</c> dictionary (R2007 and later).</summary>
    public ulong VisualStyleDictionary { get; init; }

    /// <summary>BLOCK_RECORD of <c>*Paper_Space</c>.</summary>
    public ulong PaperSpaceBlockRecord { get; init; }

    /// <summary>BLOCK_RECORD of <c>*Model_Space</c>.</summary>
    public ulong ModelSpaceBlockRecord { get; init; }

    /// <summary>The <c>ByLayer</c> linetype.</summary>
    public ulong ByLayerLinetype { get; init; }

    /// <summary>The <c>ByBlock</c> linetype.</summary>
    public ulong ByBlockLinetype { get; init; }

    /// <summary>The <c>Continuous</c> linetype.</summary>
    public ulong ContinuousLinetype { get; init; }
}

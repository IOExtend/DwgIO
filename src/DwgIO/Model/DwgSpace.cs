namespace DwgIO.Model;

/// <summary>What a block, or the block an entity is in, is part of.</summary>
public enum DwgSpace
{
    /// <summary>Not known: the block or the owner of the entity could not be resolved.</summary>
    Unknown,

    /// <summary>Model space.</summary>
    Model,

    /// <summary>The paper space of a layout, whether or not the layout was active when the drawing was saved.</summary>
    Paper,

    /// <summary>A block definition or external reference, which shows only where it is inserted.</summary>
    BlockDefinition,
}

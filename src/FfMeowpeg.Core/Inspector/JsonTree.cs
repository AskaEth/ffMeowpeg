namespace FfMeowpeg.Core.Inspector;

/// <summary>A display node of the ffprobe JSON document. Values are sanitized and length-capped.</summary>
public sealed record JsonTreeNode(
    string Name,
    string? Value,
    IReadOnlyList<JsonTreeNode> Children)
{
    public bool HasChildren => Children.Count > 0;
}

/// <summary>
/// Tree view of the raw JSON plus the budget outcome. <see cref="IsTruncated"/> tells the UI to
/// point the user at the raw JSON text when more detail is needed.
/// </summary>
public sealed record JsonTree(
    JsonTreeNode Root,
    int NodeCount,
    bool IsTruncated,
    int NodeLimit);

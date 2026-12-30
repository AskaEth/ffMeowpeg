using System.Text.Json;

namespace FfMeowpeg.Core.Inspector;

/// <summary>
/// Converts a parsed ffprobe document into bounded tree nodes so a huge JSON document cannot
/// stall the UI. Strings are flattened to one line and capped, and the total node count is limited.
/// </summary>
public static class JsonTreeBuilder
{
    public const int DefaultNodeLimit = 2000;

    private const int ValueCharacterLimit = 200;

    public static JsonTree Build(JsonElement root, int nodeLimit = DefaultNodeLimit)
    {
        if (nodeLimit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(nodeLimit), nodeLimit, "The node limit must be positive.");
        }

        var builder = new Builder(nodeLimit);
        var node = builder.Create("$", root)
            ?? new JsonTreeNode("$", null, []);

        return new JsonTree(node, builder.Count, builder.Truncated, nodeLimit);
    }

    /// <summary>Parses the retained raw JSON and builds the tree on demand (used on row expansion).</summary>
    public static JsonTree BuildFromJson(string json, int nodeLimit = DefaultNodeLimit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
        });

        return Build(document.RootElement, nodeLimit);
    }

    private sealed class Builder(int nodeLimit)
    {
        public int Count { get; private set; }

        public bool Truncated { get; private set; }

        public JsonTreeNode? Create(string name, JsonElement element)
        {
            if (Count >= nodeLimit)
            {
                Truncated = true;
                return null;
            }

            Count++;

            return element.ValueKind switch
            {
                JsonValueKind.Object => new JsonTreeNode(name, null, CreateChildren(element.EnumerateObject())),
                JsonValueKind.Array => new JsonTreeNode(name, null, CreateChildren(element.EnumerateArray())),
                _ => new JsonTreeNode(name, FormatValue(element), []),
            };
        }

        private List<JsonTreeNode> CreateChildren(IEnumerable<JsonProperty> properties)
        {
            var children = new List<JsonTreeNode>();
            foreach (var property in properties)
            {
                if (Count >= nodeLimit)
                {
                    Truncated = true;
                    break;
                }

                var child = Create(property.Name, property.Value);
                if (child is null)
                {
                    break;
                }

                children.Add(child);
            }

            return children;
        }

        private List<JsonTreeNode> CreateChildren(IEnumerable<JsonElement> items)
        {
            var children = new List<JsonTreeNode>();
            var index = 0;
            foreach (var item in items)
            {
                if (Count >= nodeLimit)
                {
                    Truncated = true;
                    break;
                }

                var child = Create($"[{index}]", item);
                if (child is null)
                {
                    break;
                }

                children.Add(child);
                index++;
            }

            return children;
        }

        private static string FormatValue(JsonElement element)
        {
            var text = element.ValueKind switch
            {
                JsonValueKind.String => element.GetString() ?? string.Empty,
                JsonValueKind.Number => element.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Null => "null",
                _ => element.GetRawText(),
            };

            text = text.ReplaceLineEndings(" ").Trim();
            return text.Length <= ValueCharacterLimit
                ? text
                : text[..ValueCharacterLimit] + "…";
        }
    }
}

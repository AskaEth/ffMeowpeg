namespace FfMeowpeg.Core.Other;

/// <summary>One <c>-metadata key=value</c> pair. An empty value clears an existing field.</summary>
public sealed record MediaMetadataEntry(string Key, string Value);

/// <summary>
/// Metadata edit applied through a stream copy: ffmpeg cannot rewrite a file in place, so the file is
/// remuxed with <c>-map_metadata</c> plus the requested <c>-metadata</c> overrides.
/// </summary>
public sealed record MetadataEditSettings
{
    public IReadOnlyList<MediaMetadataEntry> Entries { get; init; } = [];

    /// <summary>When true the existing global metadata is dropped first (<c>-map_metadata -1</c>).</summary>
    public bool ClearExisting { get; init; }

    public bool PreserveChapters { get; init; } = true;

    public void Validate()
    {
        if (Entries.Count == 0 && !ClearExisting)
        {
            throw new ArgumentException("Add at least one metadata field or clear the existing metadata.", nameof(Entries));
        }

        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Entries)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(entry.Key, nameof(entry));
            ArgumentNullException.ThrowIfNull(entry.Value, nameof(entry));

            if (entry.Key.IndexOf('=') >= 0)
            {
                throw new ArgumentException($"Metadata key '{entry.Key}' must not contain '='.", nameof(Entries));
            }

            if (entry.Value.IndexOf('\0') >= 0)
            {
                throw new ArgumentException($"Metadata value for '{entry.Key}' contains a NUL character.", nameof(Entries));
            }

            if (!keys.Add(entry.Key))
            {
                throw new ArgumentException($"Metadata key '{entry.Key}' is set twice.", nameof(Entries));
            }
        }
    }
}

using System.Text;

namespace MyDitto.Core;

public enum ClipKind
{
    Text = 0,
    Image = 1,
    Files = 2,
}

/// <summary>
/// One history entry. Holds only metadata, search text and the thumbnail (STO-11);
/// full payloads are loaded from storage on demand.
/// </summary>
public sealed class ClipItem
{
    /// <summary>Max chars of <see cref="PlainText"/> kept in memory for search and previews.</summary>
    public const int PlainTextLimit = 4096;

    private string? _searchText;
    private string? _preview;

    public long Id { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime LastUsedUtc { get; set; }
    public ClipKind Kind { get; set; }
    public byte[] Hash { get; set; } = Array.Empty<byte>();

    /// <summary>Text (truncated to <see cref="PlainTextLimit"/>) or file paths joined with '\n'.</summary>
    public string? PlainText { get; set; }

    public string? SourceApp { get; set; }
    public string? SourceTitle { get; set; }
    public long SizeBytes { get; set; }
    public int? ImgWidth { get; set; }
    public int? ImgHeight { get; set; }

    /// <summary>Original image format: PNG | DIBV5 | DIB | BITMAP.</summary>
    public string? ImgFormat { get; set; }

    /// <summary>PNG thumbnail, at most 256 px on the long side.</summary>
    public byte[]? Thumbnail { get; set; }

    public string Label => Kind switch
    {
        ClipKind.Image => ImgWidth is int w && ImgHeight is int h ? $"Image {w}×{h}" : "Image",
        ClipKind.Files => FileCount == 1 ? "1 file" : $"{FileCount} files",
        _ => "Text",
    };

    public IReadOnlyList<string> FilePaths =>
        Kind == ClipKind.Files && !string.IsNullOrEmpty(PlainText)
            ? PlainText.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            : Array.Empty<string>();

    public int FileCount => FilePaths.Count;

    /// <summary>Folded text searched by <see cref="SearchQuery"/>.</summary>
    public string SearchText => _searchText ??= BuildSearchText();

    /// <summary>Up to two lines shown in the popup row (UI-3).</summary>
    public string Preview => _preview ??= BuildPreview();

    private string BuildSearchText()
    {
        var sb = new StringBuilder();
        if (PlainText != null)
            sb.Append(PlainText.Length > PlainTextLimit ? PlainText.AsSpan(0, PlainTextLimit) : PlainText);
        if (Kind == ClipKind.Image)
        {
            sb.Append('\n').Append(Label);
            if (ImgWidth is int w && ImgHeight is int h)
                sb.Append(' ').Append(w).Append('x').Append(h);
        }
        else if (Kind == ClipKind.Files)
        {
            sb.Append('\n').Append(Label);
        }
        sb.Append('\n').Append(SourceApp).Append('\n').Append(SourceTitle);
        return TextFolding.Fold(sb.ToString());
    }

    private string BuildPreview()
    {
        const int maxLineLength = 300;
        switch (Kind)
        {
            case ClipKind.Image:
                return Label;
            case ClipKind.Files:
            {
                var paths = FilePaths;
                if (paths.Count == 0) return Label;
                if (paths.Count == 1) return paths[0];
                if (paths.Count == 2) return paths[0] + "\n" + paths[1];
                return paths[0] + "\n… and " + (paths.Count - 1) + " more";
            }
            default:
            {
                var text = PlainText ?? string.Empty;
                var lines = new List<string>(2);
                foreach (var raw in text.Split('\n'))
                {
                    var line = raw.Replace('\t', ' ').Replace('\r', ' ').Trim();
                    if (line.Length == 0) continue;
                    if (line.Length > maxLineLength) line = line[..maxLineLength];
                    lines.Add(line);
                    if (lines.Count == 2) break;
                }
                return lines.Count == 0 ? "(whitespace)" : string.Join("\n", lines);
            }
        }
    }
}

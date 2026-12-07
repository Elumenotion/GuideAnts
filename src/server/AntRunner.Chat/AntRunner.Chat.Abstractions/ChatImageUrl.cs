using System.Text.Json.Serialization;

namespace AntRunner.Chat.Abstractions;

public sealed record ChatImageUrl(string Url)
{
    /// <summary>
    /// Source path of the image within the notebook, for run-loop degradation to a
    /// text label (see MessageComposer.DowngradeSyntheticImageMessages). In-memory
    /// only: never serialized, never sent on the wire.
    /// </summary>
    [JsonIgnore]
    public string? SourcePath { get; init; }
}

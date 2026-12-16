namespace GuideAntsApi.Models.Guides;

public class SandboxWireApiConfigDto
{
    public bool Enabled { get; set; }

    public Guid? TargetAssistantId { get; set; }

    /// <summary>
    /// "assistant" (default, legacy) targets a crew assistant; "projectApi"
    /// targets the project's published wire API. Mutually exclusive with
    /// TargetAssistantId, which is ignored in project mode.
    /// </summary>
    public string? TargetMode { get; set; }

    public PublishedWireApiEndpointFlagsDto? EndpointFlags { get; set; }

    public Dictionary<string, string>? AliasMap { get; set; }

    public PublishedWireApiMaxRequestSizesDto? MaxRequestSizes { get; set; }

    public decimal? DailyLimitUsd { get; set; }

    public decimal? MonthlyLimitUsd { get; set; }
}

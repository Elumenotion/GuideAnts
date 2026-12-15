using System.ComponentModel.DataAnnotations;

namespace GuideAntsApi.Models.Guides;

/// <summary>
/// Project-level published wire API configuration. The API key is shown only
/// once at generation; only <see cref="HasApiKey"/> is exposed thereafter.
/// </summary>
public class ProjectPublishedApiDto
{
    public Guid ProjectId { get; set; }
    public bool Active { get; set; }
    public ProjectWireApiConfigDto? WireApiConfig { get; set; }
    public bool HasApiKey { get; set; }
    public List<ProjectPublishedApiModelDto> Models { get; set; } = [];
}

public class ProjectPublishedApiModelDto
{
    public Guid Id { get; set; }
    public Guid GuideId { get; set; }
    public string GuideName { get; set; } = string.Empty;

    /// <summary>Model name clients use; null means the guide name is used.</summary>
    public string? ModelName { get; set; }

    /// <summary>Effective model name: ModelName when set, otherwise GuideName.</summary>
    public string EffectiveModelName { get; set; } = string.Empty;

    public bool Enabled { get; set; }
    public Guid? NotebookId { get; set; }
    public DateTime Created { get; set; }
}

/// <summary>
/// Update payload for the project published API. Null fields are left unchanged.
/// </summary>
public class UpdateProjectPublishedApiDto
{
    public bool? Active { get; set; }
    public ProjectWireApiConfigDto? WireApiConfig { get; set; }
}

public class ProjectWireApiConfigDto
{
    public Dictionary<string, string>? AliasMap { get; set; }
    public PublishedWireApiMaxRequestSizesDto? MaxRequestSizes { get; set; }
}

/// <summary>
/// A guide added as a model of the project published API.
/// </summary>
public class AddProjectPublishedApiModelDto
{
    [Required]
    public Guid GuideId { get; set; }

    /// <summary>Optional model name override; null uses the guide's name.</summary>
    [StringLength(100)]
    public string? ModelName { get; set; }

    public bool Enabled { get; set; } = true;
}

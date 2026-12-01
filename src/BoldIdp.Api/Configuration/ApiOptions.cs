using System.ComponentModel.DataAnnotations;

namespace BoldIdp.Api.Configuration;

internal sealed class ApiOptions
{
    [Required]
    public string Name { get; init; } = "Bold IDP Server";

    [Required]
    public string Version { get; init; } = "v1";

    public string BasePath { get; init; } = "/api/v1";
}
using System.ComponentModel.DataAnnotations;

namespace CropConnect.ApiGateway.Infrastructure;

// gRPC addresses of the internal services the gateway translates REST calls to.
public sealed class DownstreamOptions
{
    public const string SectionName = "Downstream";

    [Required]
    [Url]
    public string Auth { get; set; } = "http://localhost:5298";

    [Required]
    [Url]
    public string Users { get; set; } = "http://localhost:5001";

    [Required]
    [Url]
    public string Farms { get; set; } = "http://localhost:5002";

    [Required]
    [Url]
    public string Orders { get; set; } = "http://localhost:5003";

    [Required]
    [Url]
    public string Sensors { get; set; } = "http://localhost:5004";

    [Required]
    [Url]
    public string Notifications { get; set; } = "http://localhost:5005";

    // The cluster orchestrator, which only runs on Kubernetes (the Helm chart); elsewhere its endpoints answer 503.
    [Required]
    [Url]
    public string Orchestrator { get; set; } = "http://localhost:5007";

    // The internal API key (x-api-key), for the calls the gateway makes on its own behalf: creating the
    // profile of a user who has just registered and cannot log in yet.
    [Required]
    [MinLength(32)]
    public string ApiKey { get; set; } = string.Empty;

    [Range(typeof(TimeSpan), "00:00:01", "00:05:00")]
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(15);

    // Turning an instruction into actions runs a language model, often on a CPU: much slower than any other call.
    [Range(typeof(TimeSpan), "00:00:05", "00:10:00")]
    public TimeSpan OrchestratorTimeout { get; set; } = TimeSpan.FromSeconds(170);
}

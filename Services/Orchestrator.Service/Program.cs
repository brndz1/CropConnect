using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Orchestrator.Service.Domain;
using Orchestrator.Service.Kubernetes;
using Orchestrator.Service.Language;
using Orchestrator.Service.Services;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.Services.AddGrpc();

builder.Services.AddOptions<OrchestratorOptions>()
    .BindConfiguration(OrchestratorOptions.SectionName)
    .ValidateDataAnnotations()
    .Validate(o => Quantities.TryParse(o.Guardrails.MaxCpuLimit, out _) && Quantities.TryParse(o.Guardrails.MaxMemoryLimit, out _)
                   && Quantities.TryParse(o.Guardrails.MinMemoryLimit, out _), "The guardrail limits must be Kubernetes quantities.")
    .ValidateOnStart();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(provider => new Guardrails(provider.GetRequiredService<IOptions<OrchestratorOptions>>().Value.Guardrails));
builder.Services.AddSingleton<ChangeBuilder>();
builder.Services.AddScoped<OrchestratorEngine>();
builder.Services.AddKubernetesCluster();

// Only the model's own timeout: the default resilience handler (10 s per attempt, retries) would cut off and repeat
// an answer that can take a minute on a CPU. RemoveAllResilienceHandlers is marked experimental (EXTEXP0001).
#pragma warning disable EXTEXP0001
builder.Services.AddHttpClient<IInstructionInterpreter, OllamaInterpreter>((provider, http) =>
    {
        var ollama = provider.GetRequiredService<IOptions<OrchestratorOptions>>().Value.Ollama;
        http.BaseAddress = new Uri(ollama.Url.TrimEnd('/') + "/");
        http.Timeout = ollama.Timeout;
    })
    .RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001

builder.Services.AddHealthChecks().AddCheck<KubernetesHealthCheck>("kubernetes-api");

var jwtSettings = builder.Configuration.GetSection("JwtSettings");
// Only the public key: the service can check a token but not issue one.
var jwtPublicKey = jwtSettings["PublicKey"] ?? throw new InvalidOperationException("JwtSettings:PublicKey is not configured.");

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtSettings["Issuer"],
            ValidateAudience = true,
            ValidAudience = jwtSettings["Audience"],
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = JwtSigningKeys.PublicSecurityKey(jwtPublicKey),
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30)
        };
    });
builder.Services.AddAuthorization();

var app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();

app.MapGrpcService<OrchestratorGrpcService>();
app.MapDefaultEndpoints();

await app.RunAsync();

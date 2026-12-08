using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CropConnect.ApiGateway.Tests;

// CropConnect.ServiceDefaults is shared by every service; the gateway's tests cover it.
public sealed class ServiceDefaultsTests
{
    [Fact]
    public void Data_protection_keys_stay_in_memory()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.AddServiceDefaults();
        using var app = builder.Build();

        var provider = app.Services.GetRequiredService<IDataProtectionProvider>();

        // Ephemeral: no key ring is written to the container's disk, so the service keeps no state of its own.
        Assert.IsType<EphemeralDataProtectionProvider>(provider);
        var protector = provider.CreateProtector("test");
        Assert.Equal("value", protector.Unprotect(protector.Protect("value")));
    }
}

using k8s.Models;

namespace Orchestrator.Service.Domain;

// Kubernetes quantities ("500m", "0.5", "256Mi", "1Gi") as numbers: cores and bytes.
public static class Quantities
{
    public static bool TryParse(string? text, out decimal value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        try
        {
            value = new ResourceQuantity(text.Trim()).ToDecimal();
            return value >= 0;
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException or OverflowException)
        {
            return false;
        }
    }

    public static decimal Parse(string text) =>
        TryParse(text, out var value) ? value : throw new FormatException($"'{text}' is not a Kubernetes quantity.");
}

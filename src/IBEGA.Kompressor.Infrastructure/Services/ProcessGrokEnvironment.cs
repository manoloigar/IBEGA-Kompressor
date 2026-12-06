using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.Infrastructure.Services;

public sealed class ProcessGrokEnvironment : IGrokEnvironment
{
    public string? GetVariable(string name) => Environment.GetEnvironmentVariable(name);
}

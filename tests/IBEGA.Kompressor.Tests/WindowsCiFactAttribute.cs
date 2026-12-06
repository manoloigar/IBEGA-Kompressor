namespace IBEGA.Kompressor.Tests;

/// <summary>
/// Prueba que usa WinRT. En Windows se ejecuta, incluido el job
/// <c>build-and-test</c> de <c>.github/workflows/ci.yml</c>. Fuera de Windows se omite.
/// </summary>
public sealed class WindowsCiFactAttribute : FactAttribute
{
    public WindowsCiFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Usa WinRT y solo se ejecuta en el CI de Windows.";
        }
    }
}

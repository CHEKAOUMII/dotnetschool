using System.Text;

/// <summary>
/// Measurement-only startup hook. The type must be global and named StartupHook.
/// The published shell does not reference this assembly. NavPerf sets
/// DOTNET_STARTUP_HOOKS and PENCIL2_NAVPERF_TRACE only on a measured process.
/// </summary>
public static class StartupHook
{
    public static void Initialize()
    {
        string? path = Environment.GetEnvironmentVariable("PENCIL2_NAVPERF_TRACE");
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            NavPerf.TraceHook.TraceSession.Start(path);
        }
        catch (Exception ex)
        {
            try
            {
                File.WriteAllText(path + ".hook-error.txt", ex.ToString(), new UTF8Encoding(false));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}

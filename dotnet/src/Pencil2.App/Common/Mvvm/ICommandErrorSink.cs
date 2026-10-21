// One reporting seam for failures that escape a command body.

namespace Pencil2.App.Common.Mvvm;

public interface ICommandErrorSink
{
    /// <summary>Logs and surfaces an unexpected command failure.</summary>
    void Report(Exception exception);
}

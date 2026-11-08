// Small host prompt seam used by feature view-models. The WPF adapter lives in
// Services/Session.cs and forwards to IMessageService.

namespace Pencil2.App.Common;

public interface IUserPrompts
{
    Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default);
    void Toast(string message, bool isError = false);
}

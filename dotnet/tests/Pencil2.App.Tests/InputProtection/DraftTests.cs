using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.InputProtection;
using Pencil2.App.Services;
using Pencil2.Contracts;
using Xunit;

namespace Pencil2.App.Tests.InputProtection;

public sealed class DraftTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private readonly DraftTarget _scope = new("grades-sheets", "C", "2026/2027", "Section", Subject: "M", Semester: "1");
    private readonly DraftAccessResponse _access = new(1, "deployment", "institution", RandomNumberGenerator.GetBytes(32), DraftOutcome.Unknown);
    private readonly FakeTimeProvider _clock = new();
    private readonly Dialogs _dialogs = new();
    private string _value = "unfinished synthetic input";
    private string? _status;
    private bool _current = true;
    private int _reads;

    public void Dispose() => _root.Delete(true);
    private DraftFile<string> FileFor(DraftAccessResponse? access = null, DraftTarget? scope = null) =>
        new(_root.FullName, access ?? _access, scope ?? _scope);

    private DraftSession<string> Session(Action<string?>? report = null, DraftOutcome outcome = DraftOutcome.Unknown) => new(() => _value, message =>
        {
            _status = message;
            report?.Invoke(message);
        },
        _dialogs, new ResxLocalizer(), (receipt, _) =>
        {
            _reads++;
            return Task.FromResult(_access with { Key = _access.Key.ToArray(), Outcome = receipt is null ? DraftOutcome.Unknown : outcome });
        }, () => _current, _scope, _root.FullName, _clock);

    private static Task<bool> NeverRestore(DraftSnapshot<string> item, DraftOutcome outcome) =>
        throw new InvalidOperationException();

    [Fact]
    public void SharedWindowsAccountCannotDecryptAnotherUsersDraftOrSwapDestinations()
    {
        using var first = FileFor();
        Assert.True(first.Commit(1, new(1, 1, _clock.GetUtcNow(), _value, null)));
        var file = Assert.Single(_root.GetFiles());
        Assert.DoesNotContain(_scope.Section, file.Name);
        byte[] bytes = File.ReadAllBytes(file.FullName);
        Assert.DoesNotContain(_value, Encoding.UTF8.GetString(bytes));
        using var other = FileFor(_access with { UserId = 2 });
        Assert.Null(other.Read());
        using var wrongKey = FileFor(_access with { Key = RandomNumberGenerator.GetBytes(32) });
        Assert.Throws<CryptographicException>(() => wrongKey.Read());
        using var otherYear = FileFor(scope: _scope with { Year = "2025/2026" });
        Assert.Null(otherYear.Read());
        using var otherSchool = FileFor(_access with { Institution = "other" });
        Assert.Null(otherSchool.Read());
        bytes[bytes.Length / 2] ^= 1;
        File.WriteAllBytes(file.FullName, bytes);
        using var corrupted = FileFor();
        Assert.Throws<CryptographicException>(() => corrupted.Read());
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(10, 10)]
    public async Task CheckpointAfterPauseOrContinuousEditing(int edits, int seconds)
    {
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var draft = Session(status =>
        {
            if (status?.Contains("مسودة على هذا الجهاز") == true) { saved.TrySetResult(); }
        });
        await draft.OpenAsync(NeverRestore, () => false, default);
        for (int i = 0; i < edits; i++)
        {
            if (i > 0) { _clock.Advance(TimeSpan.FromSeconds(1)); }
            _value += ",";
            draft.Changed();
        }
        _clock.Advance(TimeSpan.FromSeconds(seconds - edits + 1) - TimeSpan.FromMilliseconds(1));
        Assert.Empty(_root.GetFiles());
        _clock.Advance(TimeSpan.FromMilliseconds(1));
        await saved.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using var reader = FileFor();
        Assert.Equal(_value, reader.Read()!.Working);
    }

    [Fact]
    public async Task UnknownFormatRemainsUntouchedInMemoryOnlyMode()
    {
        using var file = FileFor();
        Assert.True(file.Commit(1, new(2, 1, _clock.GetUtcNow(), _value, null)));
        string path = Assert.Single(_root.GetFiles()).FullName;
        byte[] before = File.ReadAllBytes(path);
        using var draft = Session();
        await draft.OpenAsync(NeverRestore, () => false, default);
        Assert.False(draft.Durable);
        draft.Changed();
        Assert.False(await draft.FlushAsync());
        Assert.Contains("الذاكرة", _status);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void FailedOrLateWriteCannotReplaceOrRecreateNewerDraft()
    {
        using var file = FileFor();
        Assert.True(file.Commit(1, new(1, 1, _clock.GetUtcNow(), _value, null)));
        using var stale = FileFor();
        Assert.Equal(_value, stale.Read()!.Working);
        Assert.Throws<InvalidDataException>(() =>
            file.Commit(2, new(1, 2, _clock.GetUtcNow(), new string('x', 2200000), null)));
        using var reader = FileFor();
        Assert.Equal(_value, reader.Read()!.Working);
        Assert.True(file.Commit(3, null));
        Assert.False(file.Commit(2, new(1, 2, _clock.GetUtcNow(), _value, null)));
        Assert.Throws<IOException>(() => stale.Commit(4, new(1, 4, _clock.GetUtcNow(), _value, null)));
        Assert.Empty(_root.GetFiles());
    }

    [Fact]
    public async Task LeaveDialogCannotDiscardEditsMadeAfterItOpened()
    {
        using var draft = Session();
        await draft.OpenAsync(NeverRestore, () => false, default);
        draft.Changed();
        Assert.True(await draft.FlushAsync());
        _dialogs.Choice = 2;
        _dialogs.OnChoice = () =>
        {
            _value = "newer input";
            draft.Changed();
        };
        Assert.False(await draft.LeaveAsync(true, _ => throw new InvalidOperationException(), () => true, default));
        Assert.True(await draft.FlushAsync());
        using var reader = FileFor();
        Assert.Equal(_value, reader.Read()!.Working);
    }

    [Fact]
    public async Task StorageFailureBlocksKeepAndPreservesLastGoodCopy()
    {
        using var draft = Session();
        await draft.OpenAsync(NeverRestore, () => false, default);
        draft.Changed();
        Assert.True(await draft.FlushAsync());
        string old = _value;
        _value = "new";
        draft.Changed();
        using var locked = File.Open(Assert.Single(_root.GetFiles()).FullName + ".lock",
            FileMode.Create, FileAccess.Write, FileShare.None);
        _dialogs.Choice = 1;
        Assert.False(await draft.LeaveAsync(true, _ => throw new InvalidOperationException(), () => true, default));
        Assert.Contains("الذاكرة", _status);
        using var reader = FileFor();
        Assert.Equal(old, reader.Read()!.Working);
    }

    [Fact]
    public async Task ExpiryAndAccountSwitchDuringPromptDoNotExposeContents()
    {
        using var file = FileFor();
        Assert.True(file.Commit(1, new(1, 1, _clock.GetUtcNow(), _value, null)));
        _dialogs.OnChoice = () => _current = false;
        using var switched = Session();
        await switched.OpenAsync(NeverRestore, () => false, default);
        Assert.False(switched.CanEdit);
        Assert.Equal(1, _reads);
        _current = true;
        _clock.Advance(TimeSpan.FromDays(8));
        using var expired = Session();
        await expired.OpenAsync(NeverRestore, () => false, default);
        Assert.Empty(_root.GetFiles());
        Assert.Equal(1, _dialogs.Calls);
    }

    [Fact]
    public async Task OldInFlightReceiptRemainsBlockedWithReviewGuidanceAndBothSnapshots()
    {
        string id = Guid.NewGuid().ToString("N");
        using (var draft = Session())
        {
            await draft.OpenAsync(NeverRestore, () => false, default);
            draft.Changed();
            Assert.True(await draft.PrepareAsync("grades.store.save-many", id, _value));
            _value = "new edit";
            draft.Changed();
            Assert.True(await draft.FlushAsync());
        }
        _clock.Advance(TimeSpan.FromDays(8));
        using var after = Session(outcome: DraftOutcome.InFlight);
        await after.OpenAsync(NeverRestore, () => false, default);
        Assert.False(after.CanEdit);
        Assert.Contains("المسؤول", _status);
        using var file = FileFor();
        var stored = Assert.IsType<DraftSnapshot<string>>(file.Read());
        Assert.Equal(id, stored.Pending!.Receipt.OperationId);
        Assert.Equal("unfinished synthetic input", stored.Pending.Sent);
        Assert.Equal("new edit", stored.Working);
    }

    [Fact]
    public async Task PendingOperationHasIndependentSnapshotAfterRestartAndDoesNotAutomaticallySend()
    {
        using (var draft = Session())
        {
            await draft.OpenAsync(NeverRestore, () => false, default);
            draft.Changed();
            Assert.True(await draft.PrepareAsync("grades.store.save-many", Guid.NewGuid().ToString("N"), _value));
            _value = "15,";
            draft.Changed();
            Assert.True(await draft.FlushAsync());
        }
        _clock.Advance(TimeSpan.FromDays(8));
        using var after = Session();
        DraftSnapshot<string>? recovered = null;
        await after.OpenAsync((snapshot, _) =>
        {
            recovered = snapshot;
            return Task.FromResult(true);
        }, () => true, default);
        Assert.NotNull(recovered);
        Assert.Equal("unfinished synthetic input", recovered.Pending!.Sent);
        Assert.Equal("15,", recovered.Working);
        Assert.Equal(3, _reads);
        Assert.Null(after.Pending);
    }

    internal sealed class Dialogs : IMessageService
    {
        public int Choice { get; set; }
        public int Calls { get; private set; }
        public Action? OnChoice { get; set; }
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default)
        {
            Calls++;
            OnChoice?.Invoke();
            return Task.FromResult(Choice);
        }
        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ConfirmResult(true, null, false));
        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) { }
        public ILoadingHandle Loading(string message) => throw new NotSupportedException();
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }
    }
}

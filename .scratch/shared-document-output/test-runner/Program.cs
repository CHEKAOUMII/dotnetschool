using System.IO;
using System.Text.Json;
using Xunit.Runners;

string assembly = typeof(Pencil2.App.Tests.ShellViewModelTests).Assembly.Location;
var runner = AssemblyRunner.WithoutAppDomain(assembly);
var completed = new TaskCompletionSource<ExecutionCompleteInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
var failures = new List<object>();
string[] filters = args.Length > 0 ? args : ["ShellViewModelTests", "Pdf", "DocumentStorageTests", "BrowserProfileLeaseTests", "DocumentBrandingTests",
    "StudentsListViewModelTests", "TeachersViewModelListTests", "MvvmArchitectureTests", "XamlDesignRulesTests"];
string? currentTest = null;
int finished = 0;
runner.OnTestStarting = test => currentTest = test.TestDisplayName;
runner.OnTestFinished = _ => Interlocked.Increment(ref finished);
runner.TestCaseFilter = test => filters.Any(filter => test.TestMethod.TestClass.Class.Name.Contains(filter, StringComparison.Ordinal));
runner.OnTestFailed = failure =>
{
    failures.Add(new { failure.TestDisplayName, failure.ExceptionType, failure.ExceptionMessage });
    Console.WriteLine("[FAILED] " + failure.TestDisplayName + " — " + failure.ExceptionMessage);
};
runner.OnErrorMessage = error => completed.TrySetException(new InvalidOperationException(error.ExceptionMessage));
runner.OnExecutionComplete = outcome => completed.TrySetResult(outcome);
runner.Start(new AssemblyRunnerStartOptions { Parallel = false, PreEnumerateTheories = true });
ExecutionCompleteInfo outcome;
try { outcome = await completed.Task.WaitAsync(TimeSpan.FromMinutes(5)); }
catch (TimeoutException)
{
    runner.Cancel();
    Console.Error.WriteLine($"[INCOMPLETE] Five-minute limit reached after {finished} tests; last started: {currentTest}");
    return 2;
}
while (runner.Status != AssemblyRunnerStatus.Idle) { await Task.Delay(10); }
runner.Dispose();
var report = new { outcome.TotalTests, outcome.TestsFailed, outcome.TestsSkipped, outcome.ExecutionTime, Failures = failures };
string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
Console.WriteLine(json);
File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "test-results.json"), json);
return outcome.TestsFailed == 0 ? 0 : 1;

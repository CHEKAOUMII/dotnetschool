#if DEBUG
using System.IO;
using System.Text;
using Pencil2.App.Diagnostics;
using Pencil2.App.Tests.TestSupport;
using Xunit;

namespace Pencil2.App.Tests.Diagnostics;

public sealed class AgentUiBridgeSourceGuardTests
{
    [Fact]
    public void SnapshotOnlyBridgeIsCompileAndRuntimeGuarded()
    {
        string appSource = Path.Combine(SolutionPaths.Root, "src", "Pencil2.App");
        string bridgeFile = Path.Combine(appSource, "Diagnostics", "AgentUiBridge.cs");
        string hostFile = Path.Combine(appSource, "Services", "AppHostFactory.cs");
        string appFile = Path.Combine(appSource, "App.xaml.cs");
        string repoRoot = Directory.GetParent(SolutionPaths.Root)?.FullName
            ?? throw new InvalidOperationException("Could not resolve repository root.");
        string driverFile = Path.Combine(repoRoot, ".uitest", "Driver.cs");

        string bridge = File.ReadAllText(bridgeFile);
        string host = File.ReadAllText(hostFile);
        string app = File.ReadAllText(appFile);
        string driver = File.ReadAllText(driverFile);

        Assert.StartsWith("#if DEBUG", bridge.TrimStart());
        Assert.EndsWith("#endif", bridge.TrimEnd());
        Assert.Contains("PENCIL2_AGENT_BRIDGE", bridge);
        Assert.Contains("Environment.GetEnvironmentVariable", bridge);
        Assert.Contains("PipeOptions.CurrentUserOnly", bridge);
        Assert.Contains("#if DEBUG", host);
        Assert.Contains("AddSingleton<AgentUiBridge>", host);
        Assert.Contains("#if DEBUG", app);
        Assert.Contains("AgentUiBridge", app);
        Assert.Contains("snapshot", driver);
        Assert.Contains("LookupPicker => \"LookupPicker\"", bridge);

        string combined = string.Concat(bridge, host, app, driver);
        Assert.DoesNotContain("PENCIL2_AGENT_BRIDGE_ALLOW_WRITE", combined);
        Assert.DoesNotContain("PENCIL2_AGENT_ACT", combined);
    }

    [Fact]
    public void SensitiveLabelsAreRedactedByDefault()
    {
        Assert.True(AgentUiSnapshotPolicy.IsSensitiveLabel("كلمة سر"));
        Assert.True(AgentUiSnapshotPolicy.IsSensitiveLabel("CIN"));
        Assert.True(AgentUiSnapshotPolicy.IsSensitiveLabel("رقم PPR"));
        Assert.True(AgentUiSnapshotPolicy.IsSensitiveLabel("Massar"));
        Assert.True(AgentUiSnapshotPolicy.IsSensitiveLabel("رقم الهاتف"));
        Assert.True(AgentUiSnapshotPolicy.IsSensitiveLabel("Health status"));
        Assert.False(AgentUiSnapshotPolicy.IsSensitiveLabel("القسم"));
        Assert.False(AgentUiSnapshotPolicy.IsSensitiveLabel("المادة"));
    }

    [Fact]
    public void SnapshotRefsBecomeStaleAfterASecondSnapshot()
    {
        AgentUiRefRegistry refs = new();
        long firstGeneration = refs.BeginSnapshot();
        string firstRef = refs.Add(new object());
        Assert.True(refs.TryResolve(firstRef, out object? _));

        long secondGeneration = refs.BeginSnapshot();
        Assert.True(secondGeneration > firstGeneration);
        Assert.False(refs.TryResolve(firstRef, out object? _));
    }

    [Fact]
    public void ProtocolAcceptsOnlySnapshotAndRejectsSensitiveExtras()
    {
        Assert.True(AgentUiProtocol.TryParseSnapshotRequest(
            Encoding.UTF8.GetBytes("{\"command\":\"snapshot\"}"),
            out string snapshotError));
        Assert.Equal(string.Empty, snapshotError);

        Assert.False(AgentUiProtocol.TryParseSnapshotRequest(
            Encoding.UTF8.GetBytes("{\"command\":\"snapshot\",\"includeSensitive\":true}"),
            out string extraError));
        Assert.Equal("INVALID_REQUEST", extraError);

        Assert.False(AgentUiProtocol.TryParseSnapshotRequest(
            Encoding.UTF8.GetBytes("{\"command\":\"act\",\"steps\":[]}"),
            out string actError));
        Assert.Equal("UNSUPPORTED_COMMAND", actError);
    }

    [Fact]
    public void ReleaseOutputWhenPresentHasNoBridgeEndpointOrSymbols()
    {
        string releaseDirectory = Path.Combine(
            SolutionPaths.Root,
            "src",
            "Pencil2.App",
            "bin",
            "Release");
        if (!Directory.Exists(releaseDirectory))
        {
            return;
        }

        foreach (string file in Directory.EnumerateFiles(releaseDirectory, "*", SearchOption.AllDirectories))
        {
            if (!file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                && !file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                && !file.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            byte[] bytes = File.ReadAllBytes(file);
            Assert.False(
                ContainsAscii(bytes, "pencil2-ui-agent-"),
                $"Release bridge endpoint found in {Path.GetFileName(file)}.");
            Assert.False(
                ContainsAscii(bytes, "Pencil2.App.Diagnostics.AgentUiBridge"),
                $"Release bridge symbol found in {Path.GetFileName(file)}.");
            Assert.False(
                ContainsAscii(bytes, "PENCIL2_AGENT_BRIDGE"),
                $"Release bridge environment symbol found in {Path.GetFileName(file)}.");
        }
    }

    private static bool ContainsAscii(byte[] bytes, string text)
    {
        byte[] needle = Encoding.ASCII.GetBytes(text);
        if (needle.Length == 0 || needle.Length > bytes.Length)
        {
            return false;
        }

        for (int i = 0; i <= bytes.Length - needle.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < needle.Length; j++)
            {
                if (bytes[i + j] != needle[j])
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                return true;
            }
        }

        return false;
    }
}
#endif

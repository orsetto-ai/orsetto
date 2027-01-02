using Xunit;

namespace Desktop.Tests;

public sealed class ReportScenarioOptionsTests : IDisposable
{
    private readonly string directory = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), "orsetto-scenario-" + Guid.NewGuid().ToString("N"))).FullName;

    [Fact]
    public void Absolute_existing_directory_is_accepted()
    {
        Assert.True(App.TryReportScenarioDirectory(["--report-scenario", directory], out var selected));
        Assert.Equal(Path.GetFullPath(directory), selected);
    }

    [Theory]
    [InlineData("--report-scenario")]
    [InlineData("--report-scenario", "relative")]
    [InlineData("--report-scenario", "relative", "extra")]
    [InlineData("--streaming-demo")]
    public void Invalid_arguments_are_rejected(params string[] args)
    {
        Assert.False(App.TryReportScenarioDirectory(args, out var selected));
        Assert.Equal("", selected);
    }

    [Theory]
    [InlineData("--report-scenario=somewhere")]
    [InlineData("--REPORT-SCENARIO")]
    [InlineData("--report-scenario-extra")]
    public void Malformed_scenario_option_is_detected_and_rejected(string option)
    {
        string[] args = [option];
        Assert.True(App.HasReportScenarioOption(args));
        Assert.False(App.TryReportScenarioDirectory(args, out _));
    }

    [Fact]
    public void Missing_directory_is_rejected()
    {
        Assert.False(App.TryReportScenarioDirectory(
            ["--report-scenario", Path.Combine(directory, "missing")], out _));
    }

    [Fact]
    public void Default_profile_journal_is_not_a_scenario_directory()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify), "Orsetto-Draft-Prototype");
        Assert.False(App.TryReportScenarioDirectory(["--report-scenario", path], out _));
    }

    [Fact]
    public async Task Reopening_selected_directory_recovers_the_same_pending_run()
    {
        Assert.True(App.TryReportScenarioDirectory(["--report-scenario", directory], out var selected));
        var journal = new DraftJournal(selected);
        var run = await journal.BeginAsync(Path.Combine(directory, "weekly-report.md"), default);
        await journal.FinishAsync(run.Id, RunEvent.Pending, "Synthetic draft", default);

        var recovered = await new DraftJournal(selected).RecoverAsync(default);

        Assert.Equal(run.Id, recovered?.Id);
        Assert.Equal(RunEvent.Pending, recovered?.Last);
        Assert.Equal("Synthetic draft", recovered?.Draft);
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);
}

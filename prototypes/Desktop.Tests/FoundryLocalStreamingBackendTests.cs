using Microsoft.AI.Foundry.Local;
using Microsoft.Extensions.AI;
using Xunit;

namespace Desktop.Tests;

public sealed class FoundryLocalStreamingBackendTests
{
    [Theory]
    [InlineData("System")]
    [InlineData("User")]
    [InlineData("Assistant")]
    public void MapsTextMessages(string roleName)
    {
        var role = roleName switch
        {
            "System" => ChatRole.System,
            "User" => ChatRole.User,
            _ => ChatRole.Assistant
        };
        var mapped = FoundryLocalStreamingBackend.MapMessage(new ChatMessage(role, "synthetic input"));

        Assert.Equal(roleName, mapped.Role.ToString());
        Assert.Equal("synthetic input", mapped.Text);
    }

    [Fact]
    public void RejectsToolMessagesRatherThanSilentlyDroppingThem()
    {
        var error = Assert.Throws<NotSupportedException>(() =>
            FoundryLocalStreamingBackend.MapMessage(new ChatMessage(ChatRole.Tool, "synthetic tool result")));

        Assert.Equal("Foundry Local accepts only system, user, and assistant messages.", error.Message);
    }

    [Fact]
    public void AcceptsOnlyDefaultChatOptions()
    {
        FoundryLocalStreamingBackend.ValidateOptions(null);
        Assert.Throws<NotSupportedException>(() => FoundryLocalStreamingBackend.ValidateOptions(new ChatOptions()));
    }

    [Fact]
    public void RejectsModelSubstitutionAndToolDefinitions()
    {
        Assert.Throws<NotSupportedException>(() => FoundryLocalStreamingBackend.ValidateOptions(
            new ChatOptions { ModelId = "different-model" }));
        Assert.Throws<NotSupportedException>(() => FoundryLocalStreamingBackend.ValidateOptions(
            new ChatOptions { Tools = [AIFunctionFactory.Create(() => "synthetic")] }));
    }

    [Fact]
    public void RejectsSamplingOptionsRatherThanIgnoringThem()
    {
        Assert.Throws<NotSupportedException>(() => FoundryLocalStreamingBackend.ValidateOptions(
            new ChatOptions { Temperature = 0.2f }));
    }

    [Fact]
    public void NormalStopIsAccepted()
    {
        FoundryLocalStreamingBackend.ValidateFinishReason(FinishReason.Stop);
    }

    [Theory]
    [InlineData(FinishReason.Length)]
    [InlineData(FinishReason.Error)]
    [InlineData(FinishReason.None)]
    [InlineData(FinishReason.ToolCalls)]
    [InlineData((FinishReason)999)]
    public void NonStopFinishReasonsDoNotReportCompletion(FinishReason reason)
    {
        Assert.Throws<InferenceFailedException>(() => FoundryLocalStreamingBackend.ValidateFinishReason(reason));
    }
}

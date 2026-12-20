using Core.Agent;
using Core.Stability;
using Core.Tools;
using LlmTornado;
using LlmTornado.Code;
using Xunit;

namespace Core.Tests;

public sealed class ConversationLoopVsaCacheTests
{
    [Fact]
    public void RestoreFromMessages_ReusesSystemPromptInvariantVector()
    {
        var engine = new CountingHolographicEngine();
        var loop = new ConversationLoop(
            api: new TornadoApi([new ProviderAuthentication(LLmProviders.OpenAi, "test-key")]),
            modelName: "gpt-test",
            systemPrompt: "system",
            thinkingLevel: "off",
            toolRegistry: new ToolRegistry(),
            toolExecution: ToolExecutionMode.Sequential,
            holographicEngine: engine
        );

        loop.RestoreFromMessages([]);
        Assert.Equal(2, engine.EncodeCalls);

        loop.RestoreFromMessages([]);
        Assert.Equal(2, engine.EncodeCalls);
        Assert.Equal(1, engine.RegisterCalls);
    }

    private sealed class CountingHolographicEngine : IHolographicEngine
    {
        public int EncodeCalls { get; private set; }
        public int RegisterCalls { get; private set; }
        public int Dimensionality => 8;
        public int InvariantCount => 0;
        public double EffectiveDriftThreshold => 0;
        public int EffectiveDriftCheckInterval => 1;
        public int EffectiveDriftContextWindow => 1;

        public sbyte[] EncodeText(string text)
        {
            EncodeCalls++;
            return new sbyte[Dimensionality];
        }

        public void RegisterInvariant(
            string name,
            ReadOnlySpan<sbyte> key,
            ReadOnlySpan<sbyte> value
        ) => RegisterCalls++;

        public double CheckDrift(string name, ReadOnlySpan<sbyte> context) => 1;

        public IReadOnlyDictionary<string, double> CheckAllDrift(ReadOnlySpan<sbyte> context) =>
            new Dictionary<string, double>();

        public string[] ListInvariants() => [];

        public void ApplyProfile(ModelContextProfile profile) { }

        public void Dispose() { }
    }
}

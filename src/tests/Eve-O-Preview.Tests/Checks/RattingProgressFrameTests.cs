using System;
using EveOPreview.UI;
using Xunit;

namespace EveOPreview.Tests.Checks;

public sealed class RattingProgressFrameTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void UnknownUntilMonitoringAndCharacterDataAreAvailable()
    {
        var character = new CharacterCombatSnapshot("Pilot", null, null, null, null, null, [], 0);
        Assert.Equal(RattingProgressState.Unknown,
            RattingProgress.Evaluate(character, false, 30, Now).State);
        Assert.Equal(RattingProgressState.Unknown,
            RattingProgress.Evaluate(null, true, 30, Now).State);
        Assert.False(RattingProgress.Evaluate(null, true, 30, Now).Visible);
    }

    [Fact]
    public void OutgoingOrIncomingNpcDamageShowsGreenUntilThirtySecondsExpire()
    {
        var outgoing = new CharacterCombatSnapshot("Pilot", null, null, null, null, null, [], 0)
            { LastOutgoingNpcDamageAt = Now.AddSeconds(-10) };
        var running = RattingProgress.Evaluate(outgoing, true, 30, Now);
        Assert.Equal(RattingProgressState.Running, running.State);
        Assert.Equal(RattingProgress.GreenColor, running.Color);
        Assert.Equal(Now.AddSeconds(20), running.NextChangeAt);
        var idle = RattingProgress.Evaluate(outgoing, true, 30, Now.AddSeconds(20));
        Assert.Equal(RattingProgressState.Idle, idle.State);
        Assert.Equal(RattingProgress.RedColor, idle.Color);
        Assert.Null(idle.NextChangeAt);

        var incoming = new CharacterCombatSnapshot("Pilot", null, null, null, null, null, [], 0)
            { LastIncomingNpcDamageAt = Now.AddSeconds(-5) };
        Assert.Equal(RattingProgressState.Running,
            RattingProgress.Evaluate(incoming, true, 30, Now).State);
    }

    [Fact]
    public void PlayerDamageLocksRedThenReturnsGreenOnlyWhileRattingActivityContinues()
    {
        var character = new CharacterCombatSnapshot("Pilot", null, null, null, null, null, [], 0)
        {
            LastPlayerDamageAt = Now,
            LastOutgoingNpcDamageAt = Now.AddSeconds(10)
        };
        var locked = RattingProgress.Evaluate(character, true, 30, Now.AddSeconds(20));
        Assert.Equal(RattingProgressState.PlayerAttack, locked.State);
        Assert.Equal(RattingProgress.RedColor, locked.Color);
        Assert.Equal(Now.AddSeconds(30), locked.NextChangeAt);

        var released = RattingProgress.Evaluate(character, true, 30, Now.AddSeconds(30));
        Assert.Equal(RattingProgressState.Running, released.State);
        Assert.Equal(RattingProgress.GreenColor, released.Color);
        Assert.Equal(Now.AddSeconds(40), released.NextChangeAt);

        var idleCharacter = character with { LastOutgoingNpcDamageAt = null };
        Assert.Equal(RattingProgressState.Idle,
            RattingProgress.Evaluate(idleCharacter, true, 30, Now.AddSeconds(30)).State);
    }

    [Fact]
    public void OldPlayerDamageAloneDoesNotCountAsRunningActivity()
    {
        var character = new CharacterCombatSnapshot("Pilot", null, null, null, null, null, [], 0)
            { LastPlayerDamageAt = Now.AddSeconds(-40) };
        var frame = RattingProgress.Evaluate(character, true, 30, Now);
        Assert.Equal(RattingProgressState.Idle, frame.State);
        Assert.Equal(RattingProgress.RedColor, frame.Color);
    }
}

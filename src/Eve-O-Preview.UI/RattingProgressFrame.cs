namespace EveOPreview.UI;

public enum RattingProgressState { Unknown, Running, Idle, PlayerAttack }

public readonly record struct RattingProgressFrame(RattingProgressState State, uint? Color, DateTimeOffset? NextChangeAt = null)
{
    public bool Visible => State != RattingProgressState.Unknown && Color.HasValue;
}

/// <summary>Ratting heartbeat derived from combat receipt times; it never renders a DPS figure.</summary>
public static class RattingProgress
{
    public const uint GreenColor = 0xFF22C55E;
    public const uint RedColor = 0xFFEF4444;
    public const int DefaultTimeoutSeconds = 30;

    public static RattingProgressFrame Evaluate(CharacterCombatSnapshot? character, bool available,
        int timeoutSeconds, DateTimeOffset now)
    {
        if (!available || character is null) return default;
        var timeout = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 5, 300));
        if (character.LastPlayerDamageAt is { } playerHit && playerHit <= now && now - playerHit < timeout)
            return new(RattingProgressState.PlayerAttack, RedColor, playerHit + timeout);
        DateTimeOffset? lastRatting = null;
        foreach (var candidate in new[] { character.LastOutgoingNpcDamageAt, character.LastIncomingNpcDamageAt })
            if (candidate is { } time && time <= now && (lastRatting is null || time > lastRatting)) lastRatting = time;
        if (lastRatting is { } last && now - last < timeout)
            return new(RattingProgressState.Running, GreenColor, last + timeout);
        return new(RattingProgressState.Idle, RedColor);
    }
}

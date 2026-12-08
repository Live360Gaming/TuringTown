namespace TuringTown.Services.Ai;

/// <summary>One line of a game's chat as a model sees it: who said it (an alias, never an id) and what they said.</summary>
public readonly record struct ChatLine(string Alias, string Text);

using System.Security.Cryptography;
using TuringTown.Models;

namespace TuringTown.Services.Games;

/// <summary>One estimation question: a number most people can roughly guess and nobody needs to look up to check.</summary>
public sealed record CloseCallQuestion(string Text, double Answer, string Unit);

/// <summary>
/// Close Call's built-in questions. The game uses no AI. Every question suits a Family Friendly room, so the
/// <see cref="ContentPolicy"/> does not narrow the bank; it is taken so the bank can grow a mature set later.
/// </summary>
public static class CloseCallQuestions
{
    public static IReadOnlyList<CloseCallQuestion> All { get; } =
    [
        new("How many keys are on a standard piano?", 88, "keys"),
        new("How tall is the Eiffel Tower, to the tip?", 330, "metres"),
        new("How many bones are in an adult human body?", 206, "bones"),
        new("In what year did people first walk on the Moon?", 1969, "year"),
        new("How many minutes are there in one week?", 10080, "minutes"),
        new("How many hearts does an octopus have?", 3, "hearts"),
        new("How long is a marathon?", 42.195, "km"),
        new("How many teeth does an adult usually have?", 32, "teeth"),
        new("At what temperature does water boil at sea level?", 212, "°F"),
        new("In what year did the Titanic sink?", 1912, "year"),
        new("How many sides does a stop sign have?", 8, "sides"),
        new("How many cards are in a deck, without the jokers?", 52, "cards"),
        new("How fast does sound travel through air at room temperature?", 343, "metres per second"),
        new("How tall is Mount Everest?", 8849, "metres"),
        new("In what year did the Berlin Wall fall?", 1989, "year"),
        new("How many seconds are in a day?", 86400, "seconds"),
        new("How many time zones does Russia have?", 11, "time zones"),
        new("How far is the Moon from Earth, on average?", 384400, "km"),
        new("How many dots are there on a pair of dice, all sides counted?", 42, "dots"),
        new("How many squares are on a chessboard?", 64, "squares"),
        new("How many days are there in a leap year?", 366, "days"),
        new("How many legs do three spiders have together?", 24, "legs")
    ];

    /// <summary><paramref name="count"/> different questions in a random order (fewer if the bank runs out).</summary>
    public static IReadOnlyList<CloseCallQuestion> Pick(ContentPolicy policy, int count) =>
        All.OrderBy(_ => RandomNumberGenerator.GetInt32(int.MaxValue)).Take(Math.Clamp(count, 1, All.Count)).ToArray();
}

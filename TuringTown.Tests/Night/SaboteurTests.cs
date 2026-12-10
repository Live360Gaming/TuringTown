using System.Text.Json;
using TuringTown.Models;

namespace TuringTown.Tests;

/// <summary>
/// The Saboteur: one human secretly playing for the AI side for a whole game night. Only the server knows (a seat's
/// <see cref="PlayerSeat.IsSaboteur"/>); nothing a client receives says who it is before the Finale.
/// </summary>
public class SaboteurTests
{
    private static Room StartedRoom(int humans)
    {
        Room room = new(RoomCode.CreateRandomRoomCode(), new GameOptions { MaxPlayers = 8, MinPlayers = 2 });
        for (int i = 0; i < humans; i++) Assert.True(room.TryAddPlayer(out _, out _));
        foreach (PlayerSeat p in room.GetSeats()) room.TrySetReady(p.Id, true);
        Assert.Equal(RoomStartError.None, room.TryStart(_ => 1));
        return room;
    }

    [Fact]
    public void Only_one_human_can_be_the_saboteur_and_only_during_a_night()
    {
        Room lobby = new(RoomCode.CreateRandomRoomCode(), new GameOptions { MaxPlayers = 8, MinPlayers = 2 });
        Assert.True(lobby.TryAddPlayer(out Player? early, out _));
        Assert.False(lobby.AssignSaboteur(early!.Id)); // not in the lobby

        Room room = StartedRoom(4);
        PlayerSeat[] seats = room.GetSeats().ToArray();
        PlayerSeat bot = seats.Single(s => s.IsBot);
        PlayerSeat[] humans = seats.Where(s => !s.IsBot).ToArray();

        Assert.False(room.AssignSaboteur(bot.Id));
        Assert.False(room.AssignSaboteur(Guid.NewGuid()));
        Assert.True(room.AssignSaboteur(humans[0].Id));
        Assert.False(room.AssignSaboteur(humans[1].Id)); // one a night

        seats = room.GetSeats().ToArray();
        Assert.Equal([humans[0].Id], seats.Where(s => s.IsSaboteur).Select(s => s.Id));
        Assert.Equal(new[] { bot.Id, humans[0].Id }.Order(), seats.Where(s => s.OnAiSide).Select(s => s.Id).Order());
    }

    [Fact]
    public void Back_in_the_lobby_nobody_is_the_saboteur()
    {
        Room room = StartedRoom(4);
        Guid saboteur = room.GetSeats().First(s => !s.IsBot).Id;
        Assert.True(room.AssignSaboteur(saboteur));

        room.ResetToLobby();

        Assert.DoesNotContain(room.GetSeats(), s => s.IsSaboteur);
    }

    [Fact]
    public void Nothing_a_client_receives_carries_the_saboteur()
    {
        Room room = StartedRoom(4);
        Assert.True(room.AssignSaboteur(room.GetSeats().First(s => !s.IsBot).Id));

        string published = JsonSerializer.Serialize(room.Snapshot(), JsonSerializerOptions.Web);
        string roster = JsonSerializer.Serialize(room.GetRoster(), JsonSerializerOptions.Web);
        string snapshot = JsonSerializer.Serialize(room.GetSnapshot(), JsonSerializerOptions.Web);

        Assert.DoesNotContain("issaboteur", published, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("issaboteur", roster, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onaiside", roster, StringComparison.OrdinalIgnoreCase);
        // The room snapshot has the setting ("saboteur": "Off"), never a seat.
        Assert.DoesNotContain("issaboteur", snapshot, StringComparison.OrdinalIgnoreCase);
    }
}

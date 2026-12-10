# TuringTown

A party game night for one TV and everyone's phones: the room plays a few short games (Turing Town, Witty Bits,
Shout Out), Humans against an AI team. AI bots sit among the players with the same names and faces, and are unmasked
only at the end.

The TV opens the site and creates a room; players join on their phones with the room code. One ASP.NET Core server
runs the rooms and serves the Phaser 3 frontend.

## Run it

You need the .NET 11 SDK and Node 24.

```sh
cd game
npm ci
npm run build      # builds the frontend into ../wwwroot
cd ..
dotnet run         # http://localhost:5278
```

The bots run offline by default (`Ai:Provider=Scripted`). To use a real model, see [docs/ai-agents.md](docs/ai-agents.md).

## Test it

```sh
dotnet test TuringTown.slnx --configuration Release   # the server (what CI runs)
cd game && npm test                                    # the frontend
```

## Read more

- [docs/game-night.md](docs/game-night.md): how a night runs, scoring, the Saboteur
- [docs/game-flow.md](docs/game-flow.md): Turing Town's stages, actions and the secret of who is a bot
- [docs/hub-contract.md](docs/hub-contract.md): the SignalR hub every game shares
- [docs/witty-bits.md](docs/witty-bits.md), [docs/shout-out.md](docs/shout-out.md): the other games
- [docs/ai-agents.md](docs/ai-agents.md), [docs/content-policy.md](docs/content-policy.md),
  [docs/game-data.md](docs/game-data.md): the AI, its settings and the family-friendly policy
- [docs/narration.md](docs/narration.md): recorded narration
- [docs/RELEASING.md](docs/RELEASING.md): releases and deploys
- [CLAUDE.md](CLAUDE.md): the architecture and the repo's conventions

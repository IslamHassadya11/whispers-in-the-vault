# Whispers in the Vault

An online multiplayer 3D game of teamwork and betrayal, built with **C#, .NET 8 and
ASP.NET Core** on the server and **Three.js** in the browser.

A crew of robbers moves through a bank doing tasks: cutting the cameras, cracking the
safe, loading the getaway van. One of them is secretly an **undercover cop**, who
arrests robbers when nobody is watching and tips off the police. Robbers who find
someone in handcuffs call a meeting, talk it over, and vote out whoever they think
is the cop.

![Home screen](docs/home.png)

![Over-the-shoulder view](docs/third-person.png)

| First person | Meeting and vote |
|---|---|
| ![First person](docs/first-person.png) | ![Meeting](docs/meeting.png) |

| Lobby | Game over |
|---|---|
| ![Lobby](docs/lobby.png) | ![Game over](docs/game-over.png) |

## Play it

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download).

```sh
dotnet run --project src/WhispersInTheVault.Server
```

Open http://localhost:5000, enter a name and press **Create a room**. Friends on the
same network open the same address and join with the four-letter room code.
**Play solo with bots** starts a game right away against computer players.

| Key | Action |
|---|---|
| `W` `A` `S` `D` / arrows | Move |
| `E` (hold) | Do a task, or fix the alarm |
| `R` | Report handcuffs you found |
| `H` | Ring the bell at the lobby table for a meeting |
| `Q` | Arrest a robber (cop only) |
| `F` | Tip off the police (cop only) |
| `V` | Switch between over-the-shoulder and first person |
| Mouse | Look around in first person (click the game first) |

## How it works

```
 browser (Three.js)                    ASP.NET Core server (C#)
 ───────────────────                   ──────────────────────────
 draws the 3D world      ◄── state ──  GameLoop: ticks every room 20 times a second
 sends keys held         ── input ──►  SocketHandler: checks each command
                                       WhispersInTheVault.Game: rules, map, bots (no web code)
```

- **The server is the referee.** The browser only reports which keys are held. Movement,
  collisions with walls, task timers, arrests and votes are all decided in C#, so a
  modified client can't cheat.
- **Each player gets their own view.** `Views.For` builds what one player may see, so the
  cop's identity never reaches a robber's browser, and only caught players can see other
  ghosts. A test checks the word "Cop" never appears in a robber's data.
- **The game logic is separate from the server.** `WhispersInTheVault.Game` has no web code, no
  clock and no hidden randomness: everything goes through `Tick(dt)` and a seeded
  `Random`, so a whole game can be replayed exactly and tested without a network.
- **Bots play for real.** They find their way around the bank with breadth-first search
  over the map grid. Robber bots do their tasks, run to the alarm, report handcuffs they
  find and accuse a cop they saw making an arrest. Cop bots fake tasks, wait until a robber
  is alone, and sabotage the alarm. In meetings they talk ("I was in the Vault, trying to
  crack the safe"). If a player disconnects mid-game, a bot takes over their character.
- **Balanced with simulations.** Timings were tuned by running many bot-only games until
  both sides won about equally often.
- **Real-time networking** uses plain WebSockets and System.Text.Json. Each connection has a
  bounded send queue, so a slow browser never holds up the game loop.

The 3D client builds the bank from the same map the server uses: floors tinted per room,
walls that lower in the over-the-shoulder view and rise in first person, furniture in
every room (camera monitors, a vault door with stacks of gold, server racks with blinking
lights, lockers, the getaway van), and characters with walking, working and idle
animations. The alarm turns on spinning red lights, finished tasks throw sparks, and an
arrest flashes red and blue. Everything is made from simple shapes in code, with no model
files.

## Tests

```sh
dotnet run --project tests/WhispersInTheVault.Tests
```

The tests cover the map (every task reachable), wall collisions, roles and task dealing,
task timing, arrest range and cooldown, meetings and their limits, voting (plurality,
ties, skips), every way to win, the alarm, secret roles and ghost visibility, players
leaving mid-game, many complete bot games, exact replay from a seed, and an end-to-end
run of the real server over WebSockets (create a room, join with a code, start, move).
CI runs them on every push (`.github/workflows/ci.yml`).

## Project layout

```
src/WhispersInTheVault.Game     rules, map, match state machine, bots, per-player views
src/WhispersInTheVault.Server   ASP.NET Core host, WebSocket handler, rooms, game loop
  wwwroot/             browser client: Three.js scene, characters, HUD
tests/WhispersInTheVault.Tests  game and server tests
```

Three.js (MIT license) is bundled in `wwwroot/vendor`, so the game needs no internet
connection.

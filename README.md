# Whispers in the Vault

An online multiplayer 3D game of teamwork and betrayal, built with **C#, .NET 8 and
ASP.NET Core** on the server and **Three.js** in the browser.

A crew of robbers moves through a bank doing tasks, opens the vault together, carries
the gold to the van and makes a run for it. One of them is secretly an **undercover
cop**, who arrests robbers when nobody is watching, cuts the lights, wears other
people's faces and radios in police raids. Robbers who find someone in handcuffs free
them or call a meeting, check the camera tapes, question each other, and vote out
whoever they think is the cop.

This is **Version 2**. Version 1 (tasks only, one cop, arrests and the alarm) is kept
as the git tag `v1.0`.

![Home screen](docs/home.png)

![Over-the-shoulder view](docs/third-person.png)

| First person | Meeting and vote |
|---|---|
| ![First person](docs/first-person.png) | ![Meeting](docs/meeting.png) |

| Lobby | Game over |
|---|---|
| ![Lobby](docs/lobby.png) | ![Game over](docs/game-over.png) |

**Version 2**

| Meeting with interrogation and rumors | Camera tapes replay |
|---|---|
| ![V2 meeting](docs/v2-meeting.png) | ![CCTV](docs/v2-cctv.png) |

| The cop's abilities (Rival Crews) | Police radio, in night vision |
|---|---|
| ![Cop actions](docs/v2-cop-actions.png) | ![Radio](docs/v2-radio.png) |

| The getaway | A raid on the open vault |
|---|---|
| ![Getaway](docs/v2-getaway.png) | ![Raid](docs/v2-raid.png) |

## Play it

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download).

```sh
dotnet run --project src/WhispersInTheVault.Server
```

Open http://localhost:5000, enter a name and press **Create a room**. Friends on the
same network open the same address and join with the four-letter room code.
**Play solo with bots** starts a game right away against computer players.

| Key | Action | Who |
|---|---|---|
| `W` `A` `S` `D` / arrows | Move | everyone |
| `E` (hold) | Tasks, vault keypads, grab or load gold, free a cuffed friend, fix the alarm | everyone |
| `R` | Report handcuffs you found | everyone |
| `H` | Ring the bell at the lobby table for a meeting | everyone |
| `K` | Dust handcuffs for fingerprints | everyone |
| `C` | Watch the camera tapes or the door log (in Security) | everyone |
| `Q` | Arrest a robber | cop |
| `F` | Tip off the police (the alarm) | cop |
| `Z` | Disguise as the nearest player | cop |
| `X` | Cut the lights in this room | cop |
| `L` | Lock the nearest door | cop |
| `T` | Radio a police raid on a room | cop |
| `G` | Swipe a bag of gold from a robber | cop |
| `P` | Plant someone else's fingerprints on handcuffs | cop |
| `B` | Wipe the camera tapes | cop |
| `V` | Switch between over-the-shoulder and first person | everyone |
| Mouse | Look around in first person (click the game first) | everyone |

## What's new in Version 2

**The heist has a real plan now.** Tasks are only the start:

1. **A two-person vault door.** Two keypads must be held at the same time. If the cop
   is one of the two, the door opens at half speed, so a slow vault is a clue.
2. **Carrying gold.** Bags go from the vault to the van in the Garage, and carrying one
   slows you to 75%. The crew needs one bag per robber plus one.
3. **The getaway.** With tasks, vault and gold done, the crew has 30 seconds to reach
   the Garage, and at least half of them must make it. No meetings during the run.
4. **Handcuffs aren't the end.** An arrested robber kneels in cuffs for 20 seconds. A
   friend holding `E` next to them for 4 seconds frees them; otherwise the police take
   them away.

**Evidence, so meetings are about proof, not guesses:**

5. **CCTV.** The cameras remember the last 30 seconds. The screens in Security replay
   them, and the door log lists who walked through which door.
6. **Fingerprints.** Dusting handcuffs tells you the color family of whoever left
   prints. Some colors share a family on purpose, so it narrows things down without
   solving them.
7. **Interrogation.** Every meeting asks "Where were you 15 seconds ago?" Half the
   answers are checked against the tapes: on tape, tapes disagree, not on any tape, or
   tapes wiped.
8. **Rumors.** Each meeting brings two true sightings from the tapes.

**The cop's new tricks, each with a cost:**

9. **Disguise.** For 12 seconds the cop looks exactly like the nearest player: same name,
   same color. Witnesses and cameras are fooled, but the real player's alibi still holds
   up, and the cop goes missing from the tapes.
10. **Power cut.** A room goes dark. Robbers inside see only as far as their flashlight,
    and nobody outside can see in. The server doesn't even send what you can't see.
11. **Door lock.** Red laser bars seal a door for 10 seconds.
12. **Radio raid.** The police raid a room 15 seconds later and cuff up to two robbers in
    it. But everyone near the cop hears the radio crackle, by name.
13. **Swipe and stash.** The cop can lift a gold bag off a robber and hide it in the
    Locker Room. Three bags in the stash and the police win.
14. **Planted prints and wiped tapes.** The cop can frame someone by leaving their prints
    on handcuffs, and erase the tapes, which also makes every alibi uncheckable. The cop
    can whisper one fake rumor into each meeting, which looks exactly like the real ones.

**15. Rival Crews mode** (8+ players, a lobby switch): a Gold Crew and a Silver Crew
race for the same vault. Each crew has its own hidden cop and its own tasks and gold
count. The first crew to finish starts its getaway, and wins alone.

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
- **Secrets stay on the server.** A disguised cop is sent to everyone with the copied
  name and color. Players hidden in a dark room are left out of the data entirely. True
  alibi answers are never sent, only whether the tapes agreed.
- **Bots play for real, and use every mechanic.** They find their way around the bank
  with breadth-first search over the map grid (locked doors included). Robber bots do
  their tasks, pair up at the vault keypads, carry gold, free friends, dust handcuffs and
  run for the van. They only act on what a player in their place could know: what they
  saw, what their own inbox says (a radio crackle, a fingerprint result) and what the
  tapes say in the meeting. Cop bots blend in, arrest only when unseen, cut the lights or
  put on a disguise first, plant prints, wipe tapes, radio raids on busy rooms, lie in
  the interrogation when the truth would hurt, and whisper fake rumors. If a player
  disconnects mid-game, a bot takes over their character.
- **Balanced with simulations.** Thousands of bot-only games were run for every player
  count. The arrest cooldown is set per player count (`Rules.ArrestCooldownByPlayers`)
  so that both sides win roughly equally often in bot games.
- **Real-time networking** uses plain WebSockets and System.Text.Json. Each connection has a
  bounded send queue, so a slow browser never holds up the game loop.

The 3D client builds the bank from the same map the server uses: floors tinted per room,
walls that lower in the over-the-shoulder view and rise in first person, furniture in
every room (camera monitors, a vault door with stacks of gold, server racks with blinking
lights, lockers, the getaway van), and characters with walking, working and idle
animations. The alarm turns on spinning red lights, finished tasks throw sparks, and an
arrest flashes red and blue. In Version 2 the round vault door swings open on its hinge
while the gold's cage sinks into the floor, robbers hug gold sacks as they waddle to the
van, cuffed robbers kneel with a ring that fills as a friend frees them, locked doors
get red laser bars, dark rooms go black with a flashlight circle around you, raids flash
police lights, the garage glows green during the getaway, and a disguise turns the cop
into someone else in a puff of smoke. The camera tapes replay as a grainy top-down
recording. Everything is made from simple shapes in code, with no model files.

## Tests

```sh
dotnet run --project tests/WhispersInTheVault.Tests
```

30 tests cover the map (every task, console and door reachable), wall collisions, roles
and task dealing, task timing, arrest range and cooldown, meetings and their limits,
voting (plurality, ties, skips), every way to win, the alarm, secret roles and ghost
visibility, and players leaving mid-game. Each Version 2 mechanic has its own test: the
two-person vault and the cop slowing it, carrying speed, the getaway and its timeout,
rescues, fingerprints and planted prints, disguises fooling views, witnesses and
cameras, swiping and the stash win, power cuts hiding players, locked doors, radio
raids, CCTV and door log with wiping, the interrogation checks, rumors, and Rival Crews.
Then 40 complete bot games (checking that bots pull off getaways and use every trick),
exact replay from a seed, and an end-to-end run of the real server over WebSockets.
CI runs them on every push (`.github/workflows/ci.yml`).

## Project layout

```
src/WhispersInTheVault.Game     rules, map, match state machine, bots, per-player views
  Match.cs             lobby, meetings, voting, movement, winning
  Match.Heist.cs       tasks, vault, gold, rescues, getaway
  Match.Police.cs      the cop's abilities
  Match.Evidence.cs    cameras, door log, fingerprints, interrogation, rumors
src/WhispersInTheVault.Server   ASP.NET Core host, WebSocket handler, rooms, game loop
  wwwroot/             browser client: Three.js scene, characters, HUD
tests/WhispersInTheVault.Tests  game and server tests
```

Three.js (MIT license) is bundled in `wwwroot/vendor`, so the game needs no internet
connection.

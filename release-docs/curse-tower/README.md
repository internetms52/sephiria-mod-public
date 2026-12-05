<!-- 這個檔案是私人 repo 的 ansible/curse-tower/playbook.yml 產生的，請改 ansible/curse-tower/templates/README.md.j2 或 vars/intro.yml，不要直接改這裡。 -->
# Sephiria Curse Tower

English | [繁體中文](README.zh-TW.md)

![The Curse Tower entrance](images/workshop_0.png)

A new route alongside the normal stages: the Curse Tower. Take quests from a board in the tower camp, accept curses on purpose for better rewards, and climb the tower one floor after another.

- Version: 0.3.0 ([changelog](CHANGELOG.md))
- [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3844132224)
- Multiplayer supported (everyone in the party needs the mod)

> The screenshots show the Traditional Chinese game UI.

## How to enter

On the **first floor of the Mole Stronghold**, find the broken Ominous Giant Statue and press `F` to inspect it. This takes you into the Curse Tower.

![Interacting with the statue](images/curse-tower-entrance.png)

The stairs down from the camp take you back to the statue, so you can continue your normal run.

## The camp

Every tower starts at a camp. In the camp you'll find:

| | |
|---|---|
| ![Camp center](images/center-of-camp.png) | **Merchant**: restocks every time you return, with a rotating featured category. |
| ![Camp top](images/upper-of-camp.png) | **Quest board**: press `F` to open it. Picking a quest sends you off right away (see the next section). |
| ![Camp left](images/left-side-of-camp.png) | **Fruit stand**: set up extra "tower fruits" for this run. |

Experience and backpack shops may also appear.

### Book stack: tower music

Below the camp's up-stairs there is a glowing book stack. Press `F` to browse it and pick a book:

- A region's record (Woodlands, Mole Stronghold, Rooted Cave, Library or Wasteland): the tower's normal floors play that region's field music.
- The temple's record: back to the original temple music.

Boss music doesn't change. Your choice is remembered, so you only need to pick once. In multiplayer, each player picks the music they hear.

## The quest board

![The quest board](images/curse-tower-task-kanban.png)

Press `F` at the board in the camp to open it. **Picking a quest teleports the party to it right away.** In multiplayer, only the host can pick a quest, same as in the base game, and all living players must gather near the board first.

Each board has **6 quests** of two kinds:

- **Normal quest** (yellow title): defeat the enemies in the temple and get the one reward shown on the board.
- **Curse quest** (red [Curse] title): when you accept it, one of this run's Root's Retreat curses goes up **immediately and permanently**. On top of the reward, you also get a lottery room with a random reward.

The board uses the same icons as the base game's Woodlands board:

- **Reward column**: for example, the winged arrow is money and the scales are a merchant. Curse quests show **?** in the reward column; hover over the quest to see the reward.
- **Icon before the title**: quests with a mini-boss have an extra icon before their title.

Hover over a quest to see the details: the reward, the lottery room, and what the curse does once accepted.

![Quest details](images/kanban-task-example-desc.png)

Completed quests are stamped **Resolved!**. **Complete 3 quests** to unlock the tower's king. Defeat it to move on to the next tower.

![A completed quest](images/finished-task-example.png)

### Tower difficulty

Tower n follows stage n of the current chapter: same region boss, same monster types and stat bonuses. The last tower ends with the chapter's usual final boss.

## Curses

When you accept a curse quest, the screen shows the curse you got and what it does. Curses last for the rest of the run.

![Gaining a curse](images/curse-notification.png)

Curses aren't only a penalty:

- On a curse quest's floor, artifact rarity gets extra luck, and clear rewards are more likely.
- Monsters drop more money the higher your Root's Retreat level (+10% per level).

**Heavy Heart is never drawn as a curse.** If you want to play with it, turn it on yourself in Root's Retreat before you set out.

## Rewards

- **Miracle**: your first completed quest of the run leads to a Miracle room (pick 1 of 3). This is the only Miracle in the tower.
- **Obelisk room**: each board hides one bonus Obelisk room behind a random quest. Half the time, the room holds an **iron maiden** instead, with Manok the vampire bat beside it: give blood (33% of your max HP) for an artifact.
- **Inventory Slot**: quests can also reward an Inventory Slot (+2 slots).
- **Heal after bosses**: bosses whose room has no healing leave a heal in the reward area after they die, like the other bosses (not the final boss).

![The Miracle room](images/miracle.png)

## Fruit stand

At the camp's fruit stand you can set up extra "tower fruits" for this run, on top of your normal fruit skewer. In multiplayer, each player has their own.

Note: a bond artifact never drops if either of its categories is at −50% (a single negative fruit is enough). This is how the base game works; the game doesn't say so.

![The fruit stand](images/additional-fruit-skewer.png)

## Settings

After loading a save, go to **Options > Gameplay tab > bottom > Sephiria Curse Tower** to choose which optional curses can be drawn:

| Curse | Default |
|---|---|
| Festival of Blood | Off |
| Tension | Off |
| Severed Exchange | On |

The settings page only appears after loading a save. It isn't available at the title screen.

## Multiplayer

- **Everyone** in the party needs the mod.
- The host moves the party; all living players must gather within range before moving on.

## Install and remove

1. Subscribe on the [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3844132224).
2. Enable it in the in-game mod list.

To stop playing the tower, turn the mod off in the mod list (the game asks for a restart).

<!-- 這個檔案是私人 repo 的 ansible/curse-tower/playbook.yml 產生的，請改 ansible/curse-tower/vars/changelog.yml，不要直接改這裡。 -->
# Sephiria Curse Tower: changelog

English | [繁體中文](CHANGELOG.zh-TW.md) | [Back to README](README.md)

## 0.3.0

- New: tower bosses whose room has no healing now leave a heal in the reward area after they die, like the other bosses (not the final boss).
- Change: quest board rewards are now dealt from one deck for the whole run, so no reward type is missing for more than one board in a row.
- Change: reward crystals in the tower now pick an artifact's category first, then the artifact. Fruit skewer bonuses now match what you actually get more closely.
- Change: reading the Obelisk in the tower's bonus room now has about a 1 in 12 chance to lower a random stat (obelisks outside the tower are unchanged).
- Fix: the tower fruit stand no longer shows the Sapphire bonus icon (tower fruit can't get the Sapphire bonus).
- Fix (multiplayer): after beating the Abyss boss, the exit portal could send the whole party to the story temple instead of back to the tower. This happened when more than one player used the portal.

## 0.2.0

- New: a glowing book stack in the camp. Read one of the books to change the music on the tower's normal floors to that region's field music (Woodlands, Mole Stronghold, Rooted Cave, Library or Wasteland). Boss music doesn't change, and your choice is remembered.
- New: the bonus Obelisk room now has a 50% chance to hold an iron maiden instead, with Manok the vampire bat beside it. Give blood (33% of your max HP) for an artifact.
- New: quests on the board can now reward an Inventory Slot (+2 slots).
- Fix: the Lucky Medal now works in the tower: once per tower at the camp merchant, and once per merchant reward room. Before, the tower's merchants counted as the same few merchants, so it only paid out a few times per run.
- Multiplayer: everyone in the party needs the same mod version.

## 0.1.0

- First release.

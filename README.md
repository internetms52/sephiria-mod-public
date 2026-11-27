<!-- 這個檔案是產生出來的，不要直接修改。改 mod 介紹請改私人 repo 的 ansible/<mod>/vars/intro.yml，改版面請改 ansible/introduction/templates/README.md.j2。 -->
# Sephiria Mods

[Sephiria](https://store.steampowered.com/app/2436940/) 的 mod。各 mod 的完整說明請看各自的文件。

Mods for [Sephiria](https://store.steampowered.com/app/2436940/). See each mod's docs for details.

## Curse Tower（詛咒之塔）

![Curse Tower](release-docs/curse-tower/images/workshop_0.png)

在一般關卡之外，多一條「詛咒之塔」路線。在塔的營地看板接任務，主動接下詛咒換取更好的獎勵，一座一座往上打。

A new route alongside the normal stages: the Curse Tower. Take quests from a board in the tower camp, accept curses on purpose for better rewards, and climb the tower one floor after another.

- 版本 / Version：0.2.0
- [詳細說明 / Details](release-docs/curse-tower/README.md)
- [Steam 創意工坊 / Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3844132224)

## Weapon Balance（武器平衡）

調整 Sephiria 部分弱勢武器、道具與連擊平衡的 BepInEx mod。

A BepInEx mod that rebalances some underpowered weapons, items and combos in Sephiria.

- [詳細說明 / Details](release-docs/weapon-balance/README.md)

## 建置 / Build

需要 .NET SDK。遊戲本體的 dll 從遊戲資料夾引用，不包含在本 repo 中。

Requires the .NET SDK. Game DLLs are referenced from your game folder and are not included in this repository.

```sh
dotnet build src/<專案資料夾> -c Release -p:GameDir="<遊戲路徑>"
```

## 注意事項 / Notes

- 遊戲更新後 patch 可能失效。
- 本 repo 的 mod 與 Sephiria 開發商無關。
- Game updates may break patches. These mods are not affiliated with the developer of Sephiria.

## 授權 / License

本 repo 的程式碼與文件採用 [MIT](LICENSE) 授權。

Sephiria 遊戲本體、名稱、素材，以及說明文件中的遊戲截圖，權利皆屬於 TEAM HORAY，不在 MIT 授權範圍內。

Code and documentation in this repository are licensed under [MIT](LICENSE). Sephiria and its assets (including the in-game screenshots used in the docs) belong to TEAM HORAY and are not covered by this license.

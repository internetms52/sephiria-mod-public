# Sephiria Weapon Balance

調整 Sephiria 部分弱勢武器、道具與連擊平衡的 BepInEx mod。

- 測試版本：Sephiria v1.1.3
- 所有數值都能在設定檔調整，不用重新編譯。

## 功能

### 大劍：旋風斬格擋

蓄滿力放出旋風斬的瞬間，開啟與匕首相同的格擋窗口。窗口內格擋成功時：

- 退還部分 MP
- 這一刀旋風斬傷害提高（只加在這一刀）
- 格擋系飾品同樣會觸發

| 設定（`[GreatswordParry]`） | 預設 | 說明 |
| --- | --- | --- |
| `Enabled` | `true` | 開關 |
| `WindowSeconds` | `0.28` | 格擋窗口秒數（匕首為 0.2833） |
| `MpRefundRatio` | `0.5` | 格擋成功退還 MP 的比例，0 = 不退 |
| `ParryDamageBonusPercent` | `31` | 格擋成功時這一刀的額外傷害 %，0 = 不加 |

### 紅布碎片：每個減益增傷

「對敵人造成傷害時，每個施加給目標的減益將額外造成 X% 的傷害。」

- 原版未強化 / +1 / +2 / +3 為 4 / 5 / 7 / 10%，改為 6 / 7 / 9 / 12%（其他等級維持與未強化的差距）。
- 遊戲內說明文字同步顯示新數值。

| 設定（`[RedCloth]`） | 預設 | 說明 |
| --- | --- | --- |
| `Enabled` | `true` | 開關 |
| `PercentPerDebuff` | `6` | 未強化時每個減益的額外傷害 % |

### 中和劑·黑：減益傷害

「使用減益造成的傷害 +X%」＋「爆擊機率 -X%」。

- 原版減益傷害只加在減益本身的持續傷害上，+4% 幾乎沒有效果，卻要付出爆擊代價。
- 減益傷害原版 4 / 8 / 12 / 16%，改為 10 / 14 / 18 / 22%。
- 爆擊代價原版 10 / 10 / 6 / 6%，改為依等級加重 6 / 7 / 8 / 10%：混合配裝可以停在低等級，純 DoT 再升滿。

| 設定（`[Neutralizer]`） | 預設 | 說明 |
| --- | --- | --- |
| `Enabled` | `true` | 開關 |
| `DebuffDamageStartPercent` | `10` | 未強化時的減益傷害 % |
| `CriticalPenaltyByLevel` | `6,7,8,10` | 每個等級扣的爆擊機率 %（逗號分隔，不夠的等級沿用最後一個；留空 = 原版） |

### 湖泊連擊：低血量時由 MP 承受傷害

湖泊連擊新增：「生命值低於 30% 時，受到的傷害改由 MP 承受。」

| 件數 | 原版效果 | 新增 |
| --- | --- | --- |
| (3) | 最大MP +20、MP再生 +5 | 受到1點傷害消耗4MP |
| (6) | 最大MP +30、消耗MP的能力傷害 +10% | 受到1點傷害消耗3MP |
| (9) | 最大MP +40、消耗MP的能力傷害 +25% | 受到1點傷害消耗2MP |

- 定位是「不得已時的保命手段」：HP 健康時 MP 全留給放招，危急時 MP 變成第二條血，代價是招式放不出來。
- 只吸收「這一下會讓 HP 掉到 30% 以下」的部分；吸收的是防禦、護盾減免後的傷害，所以搭配防禦效果更好。
- 閃避照常有效（不同於原版的 MP 護盾）。
- 生效期間護盾歸 0，也無法獲得新的護盾（例如衝刺護盾）。
- 戰鬥中 MP 回復很慢，實際上是每場戰鬥一筆 MP 預算。

| 設定（`[LakeCombo]`） | 預設 | 說明 |
| --- | --- | --- |
| `Enabled` | `true` | 開關 |
| `HpThresholdPercent` | `30` | 生命值低於此 % 時生效 |
| `MpPerDamage3` | `4` | 3 件時每 1 點傷害消耗的 MP，0 = 此階不生效 |
| `MpPerDamage6` | `3` | 6 件時 |
| `MpPerDamage9` | `2` | 9 件時 |

### 荊棘：加入額外物理傷害

原版荊棘反傷 = 防禦 × 荊棘%，只看防禦，物理 build 用不上。改為：

```
反傷 = (防禦 + 額外物理傷害 × 權重) × 荊棘% × (1 + 物理增幅%)
```

- 額外物理傷害 = 物理傷害扣掉角色基礎值（20），也就是道具、連擊、增益等提供的部分。
- 用加法而不是乘法，避免高防禦 × 高荊棘% 失控。
- 防禦為 0 時，只要有荊棘% 與額外物理傷害也會觸發。
- 反傷仍會吃一般爆擊與全傷害加成，並被敵人防禦減免。

| 設定（`[Thorns]`） | 預設 | 說明 |
| --- | --- | --- |
| `Enabled` | `true` | 開關 |
| `PhysicalWeightPercent` | `100` | 額外物理傷害加進荊棘的比例 %，0 = 不加 |

## 安裝

1. 安裝 **BepInEx 5.4.x（x64）**：到 [BepInEx Releases](https://github.com/BepInEx/BepInEx/releases) 下載 `BepInEx_win_x64_5.4.xx.zip`（不要下載 6.x / IL2CPP 版）。
2. 把 zip **根目錄的所有東西**解壓到遊戲根目錄（與 `Sephiria.exe` 同層）：

   ```
   Sephiria\
   ├── BepInEx\
   ├── winhttp.dll           ← 必要，少了它 BepInEx 不會啟動
   ├── doorstop_config.ini   ← 必要
   ├── .doorstop_version
   ├── changelog.txt
   └── Sephiria.exe
   ```

   > 只複製 `BepInEx\` 資料夾是常見錯誤：遊戲會照原樣啟動，`config\`、`plugins\` 也不會出現。
3. 啟動遊戲一次，進到主選單後關閉。`BepInEx\` 下會產生 `config\`、`plugins\`。
4. 把 `SephiriaWeaponBalance.dll`（從 Releases 下載，或自行建置）放進 `BepInEx\plugins\`。
5. 再啟動遊戲。成功的話 `BepInEx\LogOutput.log` 會出現 `Sephiria Weapon Balance ... loaded`，
   並產生設定檔 `BepInEx\config\sephiria.weaponbalance.cfg`。

修改設定檔後需重新啟動遊戲才會生效。

**移除**：刪掉 `BepInEx\plugins\SephiriaWeaponBalance.dll` 即可；要完全移除 BepInEx，再刪掉 `winhttp.dll`、`BepInEx\`、`doorstop_config.ini`、`.doorstop_version`。
也可以用 Steam「驗證遊戲檔案完整性」還原。

## 多人連線

傷害、格擋等判定都在房主端：

- **房主有裝**：效果對房間內所有玩家生效。
- **房主沒裝**：即使自己有裝也不會生效。
- 說明文字（例如湖泊連擊新增的那幾行）在各自電腦顯示，沒裝的人看到的是原版說明，但效果照房主的設定運作。建議房內玩家都安裝。

## 建置

需要 .NET SDK。

```sh
dotnet build src/SephiriaWeaponBalance -c Release
```

- 遊戲路徑預設為 `C:\Program Files (x86)\Steam\steamapps\common\Sephiria`，
  裝在其他位置時用 `-p:GameDir=遊戲路徑` 或環境變數 `GameDir` 指定。
- BepInEx 參考從 NuGet（`nuget.bepinex.dev`）取得；遊戲本體的 dll 從遊戲資料夾引用，不包含在本 repo 中。
- 若遊戲目錄已有 `BepInEx\plugins\`，建置後會自動複製 dll 過去。

## 注意事項

- 遊戲更新後 patch 可能失效。log 出現 `effect disabled`、`not found` 之類訊息時，代表對應功能沒有套用。
- 本 mod 與 Sephiria 開發商無關。

## 授權

[MIT](../LICENSE)

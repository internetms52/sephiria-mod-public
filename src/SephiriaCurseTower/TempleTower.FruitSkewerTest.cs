using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Mirror;
using UnityEngine;

namespace SephiriaCurseTower
{
    /// <summary>
    /// 高塔水果原型（DebugTools，F5）：用「高塔模式」打開原版水果串面板。
    ///
    /// 高塔水果直接接在 spawner.consumeFruitSkewerBonus（這一局吃掉的水果清單）的最後面，另外記「高塔水果幾顆」(N)：
    ///   清單 = [大廳的水果 ...][高塔水果 × N]
    /// 原版會把這份清單存進這一局的存檔、讀檔時還原並加回權重，屬性面板的水果串加成、結算畫面也都讀這份清單，
    /// 所以只要多存 N（跟清單一起存在 SaveManager.CurrentRun）。
    ///
    ///   - 打開時：面板只放高塔水果（清單最後 N 顆），隱藏自適應按鈕。
    ///   - 效果欄：顯示「大廳 + 高塔」合併後的效果（跟實際掉落一致），大廳有、高塔沒放的分類也列出來。
    ///   - 關閉時：不寫回大廳存檔；拿掉清單最後 N 顆（扣權重），接上新的（加權重），更新 N。
    /// 多人：清單是原版的 SyncList，客戶端本來就有；N 只在主機的存檔。
    ///   客戶端打開水果攤時先問主機 N（HostChannel），主機回覆（ClientChannel）後才開面板；關閉時一樣送給主機套用。
    /// </summary>
    internal static partial class TempleTower
    {
        private const string TowerFruitCountKey = "TempleTower_TowerFruitCount";   // + 玩家存檔編號
        private static bool towerFruitMode;
        // 客戶端：主機回覆的 N（每次打開前重新問），以及是否在等回覆
        private static int clientTowerFruitCount;
        private static bool waitingTowerFruitCount;

        /// <summary>註冊高塔水果的訊息（Plugin 啟動時呼叫）：主機收套用、收詢問；客戶端收回覆。</summary>
        internal static void RegisterTowerFruitMessages()
        {
            HostChannel.Register<TowerFruitMessage>((player, message) => ReplaceTowerFruits(player, message.Fruits));
            HostChannel.Register<TowerFruitCountRequest>((player, message) =>
            {
                int n = player != null ? TowerFruitCount(player.spawner) : 0;
                Plugin.Log.LogInfo($"[FruitTest] {(player != null ? player.name : "?")} asked for tower fruit count: {n}");
                ClientChannel.Send(player, new TowerFruitCountMessage { Count = n });
            });
            ClientChannel.Register<TowerFruitCountMessage>(OnTowerFruitCountReceived);
        }

        private static string TowerFruitKey(PlayerSpawner spawner) => $"{TowerFruitCountKey}_P{spawner.currentPlayerIdxForSave}";

        /// <summary>這個玩家目前的高塔水果顆數（清單最後幾顆）。主機讀存檔；客戶端用主機回覆的值。</summary>
        private static int TowerFruitCount(PlayerSpawner spawner)
        {
            if (spawner == null) return 0;
            int n;
            if (NetworkServer.active)
            {
                if (SaveManager.CurrentRun == null) return 0;
                n = SaveManager.CurrentRun.GetInt(TowerFruitKey(spawner), 0);
            }
            else
            {
                n = clientTowerFruitCount;
            }
            return Mathf.Clamp(n, 0, spawner.consumeFruitSkewerBonus.Count);
        }

        /// <summary>客戶端：收到主機回覆的 N，正在等的話就打開面板。</summary>
        private static void OnTowerFruitCountReceived(TowerFruitCountMessage message)
        {
            clientTowerFruitCount = message.Count;
            Plugin.Log.LogInfo($"[FruitTest] tower fruit count from host: {message.Count}");
            if (!waitingTowerFruitCount) return;
            waitingTowerFruitCount = false;
            OpenTowerFruitPanel(countReady: true);
        }

        private static List<GridInventory.ItemDropBonusData> LobbyFruits(PlayerSpawner spawner)
        {
            int lobby = spawner.consumeFruitSkewerBonus.Count - TowerFruitCount(spawner);
            return spawner.consumeFruitSkewerBonus.Take(lobby).ToList();
        }

        private static List<GridInventory.ItemDropBonusData> TowerFruits(PlayerSpawner spawner)
        {
            int n = TowerFruitCount(spawner);
            return spawner.consumeFruitSkewerBonus.Skip(spawner.consumeFruitSkewerBonus.Count - n).ToList();
        }

        /// <summary>
        /// 用高塔模式打開水果串面板（營地水果攤、F5 測試鍵共用）。
        /// 客戶端第一次呼叫時先問主機 N，收到回覆（OnTowerFruitCountReceived）再呼叫一次才真的打開。
        /// </summary>
        private static void OpenTowerFruitPanel() => OpenTowerFruitPanel(countReady: false);

        private static void OpenTowerFruitPanel(bool countReady)
        {
            try
            {
                UIManager ui = UIManager.Instance;
                var byType = ui != null ? Traverse.Create(ui).Field("uiElementsByTypename").GetValue() as IDictionary : null;
                if (byType == null || !byType.Contains(nameof(UI_FruitSkewerPanel)))
                {
                    Plugin.Log.LogWarning("[FruitTest] UI_FruitSkewerPanel is NOT registered in this scene");
                    return;
                }
                UI_FruitSkewerPanel panel = ui.GetElement<UI_FruitSkewerPanel>();
                PlayerAvatar observer = GameCamera.Instance != null ? GameCamera.Instance.Observer : null;
                if (observer == null || observer.spawner == null || panel.IsOpened) return;
                if (NetworkServer.active)
                {
                    if (SaveManager.CurrentRun == null) return;
                }
                else if (!countReady)
                {
                    // 客戶端：N 在主機的存檔，先問，收到回覆再開
                    waitingTowerFruitCount = true;
                    HostChannel.Send(observer, new TowerFruitCountRequest());
                    return;
                }
                panel.Connect(observer.gameObject);
                towerFruitMode = true;
                panel.Open();
                Plugin.Log.LogInfo($"[FruitTest] tower-mode panel opened; lobby: {FruitText(LobbyFruits(observer.spawner))} | tower: {FruitText(TowerFruits(observer.spawner))}");
            }
            catch (Exception e)
            {
                towerFruitMode = false;
                Plugin.Log.LogError($"[FruitTest] failed: {e}");
            }
        }

        // 打開後：原版已經放好大廳的水果和自適應，這裡全部清掉，換成高塔水果
        [HarmonyPatch(typeof(UI_FruitSkewerPanel), nameof(UI_FruitSkewerPanel.OnOpened))]
        [HarmonyPostfix]
        private static void FruitPanel_OnOpened_Postfix(UI_FruitSkewerPanel __instance)
        {
            if (!towerFruitMode) return;
            try
            {
                __instance.ResetFruitSkewer();   // 清掉大廳水果，也會關掉自適應
                SetAdaptiveButtonsVisible(__instance, false);
                PlayerSpawner spawner = GameCamera.Instance.Observer.spawner;
                foreach (var fruit in TowerFruits(spawner))
                {
                    if (ItemDatabase.FindItemCategory(fruit.categoryName) != null)
                    {
                        __instance.AddFruit(fruit.categoryName, fruit.weight, isForce: true);
                    }
                }
                __instance.UpdateEffectInfo();
                __instance.RefreshCategoryButtonLockState();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[FruitTest] OnOpened failed: {e}");
            }
        }

        // 效果欄：原版只算面板上的水果，高塔模式改成「大廳 + 面板上的高塔水果」合併
        [HarmonyPatch(typeof(UI_FruitSkewerPanel), nameof(UI_FruitSkewerPanel.UpdateEffectInfo))]
        [HarmonyPostfix]
        private static void FruitPanel_UpdateEffectInfo_Postfix(UI_FruitSkewerPanel __instance)
        {
            if (!towerFruitMode) return;
            try
            {
                var effectInfoList = Traverse.Create(__instance).Field("effectInfoList").GetValue<Dictionary<string, UI_FruitSkewerEffectInfo>>();
                PlayerSpawner spawner = GameCamera.Instance.Observer.spawner;
                // 大廳的水果
                var net = new Dictionary<string, int>();
                foreach (var f in LobbyFruits(spawner)) net[f.categoryName] = net.TryGetValue(f.categoryName, out int v) ? v + f.weight : f.weight;
                // 面板上的高塔水果（沒超過上限的那些，原版放在 effectInfoContainer；超過的在 _ERROR，不算）
                foreach (var f in PanelFruits(__instance, withinLimitOnly: true)) net[f.Key] = net.TryGetValue(f.Key, out int v) ? v + f.Value : f.Value;

                foreach (var pair in net)
                {
                    if (!effectInfoList.TryGetValue(pair.Key, out UI_FruitSkewerEffectInfo info))
                    {
                        if (pair.Value == 0 || ItemDatabase.FindItemCategory(pair.Key) == null) continue;
                        // 大廳有、高塔沒放的分類：補一列
                        info = UnityEngine.Object.Instantiate(__instance.effectInfoPrefab, __instance.effectInfoContainer);
                        info.SetCategoryIcon(pair.Key);
                        effectInfoList.Add(pair.Key, info);
                    }
                    info.SetEffectText(EffectText(pair.Value));
                }
                __instance.effectInfoErrorContainer.SetAsLastSibling();
                // 藍寶石加成只在開局發放，局中加的水果拿不到：不顯示提示
                if (__instance.sapphireBonusEnabledMessageText != null) __instance.sapphireBonusEnabledMessageText.gameObject.SetActive(false);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[FruitTest] UpdateEffectInfo failed: {e}");
            }
        }

        // 藍寶石圖示：原版在正向框的水果、和上方分類圖示標出有藍寶石加成的分類。
        // 高塔水果拿不到藍寶石加成（只在開局發），所以高塔模式不亮。兩個方法都只管顯示。
        [HarmonyPatch(typeof(UI_FruitSkewerSelectedIcon), nameof(UI_FruitSkewerSelectedIcon.ActivateSapphireBonus))]
        [HarmonyPrefix]
        private static bool FruitSelectedIcon_ActivateSapphireBonus_Prefix() => !towerFruitMode;

        [HarmonyPatch(typeof(UI_FruitSkewerCategoryIcon), nameof(UI_FruitSkewerCategoryIcon.ActivateSapphireBonus))]
        [HarmonyPrefix]
        private static bool FruitCategoryIcon_ActivateSapphireBonus_Prefix() => !towerFruitMode;

        /// <summary>照原版 UpdateEffectInfo / UI_FruitSkewerListTooltip 的算法顯示一個分類的總效果。</summary>
        private static string EffectText(int net)
        {
            if (net == 0) return "-%";
            bool plus = net > 0;
            int percent = KeywordDatabase.GetConstValue("adaptiveItemDropUnitPercent") * net *
                          KeywordDatabase.GetConstValue(plus ? "fruitSkewerPlusValue" : "fruitSkewerMinusValue");
            if (percent <= -100) return "<color=red>BANNED</color>";
            return $"<color={(plus ? "green" : "red")}>{percent}%</color>";
        }

        /// <summary>面板上選的水果（照選的順序）；withinLimitOnly = 只取沒超過格數上限的。</summary>
        private static List<KeyValuePair<string, int>> PanelFruits(UI_FruitSkewerPanel panel, bool withinLimitOnly)
        {
            var selected = Traverse.Create(panel).Field("selectedFruitDataPairList").GetValue() as IDictionary;
            var list = new List<KeyValuePair<string, int>>();
            if (selected == null) return list;
            foreach (object key in selected.Keys)
            {
                var data = (UI_FruitSkewerPanel.FruitData)key;
                list.Add(new KeyValuePair<string, int>(data.category, data.value));
            }
            if (withinLimitOnly)
            {
                int max = Traverse.Create(panel).Property("MaxSelectedFruitCount").GetValue<int>();
                list = list.Take(max).ToList();
            }
            return list;
        }

        // 關閉時的存檔：高塔模式不寫大廳，改成更新清單最後的高塔水果
        [HarmonyPatch(typeof(UI_FruitSkewerPanel), "SaveFruitSkewerData")]
        [HarmonyPrefix]
        private static bool FruitPanel_Save_Prefix(UI_FruitSkewerPanel __instance)
        {
            if (!towerFruitMode) return true;
            try
            {
                // 套用在主機上做（清單、權重、N 都在主機）：經由 HostChannel 送過去，自己是主機就直接處理
                PlayerAvatar observer = GameCamera.Instance.Observer;
                var fruits = PanelFruits(__instance, withinLimitOnly: true);
                HostChannel.Send(observer, new TowerFruitMessage { Fruits = fruits });
                // 客戶端：主機套用後 N 就是這個數（下次打開還是會重新問主機）
                if (!NetworkServer.active) clientTowerFruitCount = fruits.Count;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[FruitTest] save failed: {e}");
            }
            return false;
        }

        [HarmonyPatch(typeof(UI_FruitSkewerPanel), nameof(UI_FruitSkewerPanel.OnClosed))]
        [HarmonyPostfix]
        private static void FruitPanel_OnClosed_Postfix(UI_FruitSkewerPanel __instance)
        {
            if (!towerFruitMode) return;
            towerFruitMode = false;
            SetAdaptiveButtonsVisible(__instance, true);   // 還原，大廳開面板時才正常
        }

        private static void SetAdaptiveButtonsVisible(UI_FruitSkewerPanel panel, bool visible)
        {
            if (panel.adaptiveItemDropBonusOnButton != null) panel.adaptiveItemDropBonusOnButton.gameObject.SetActive(visible);
            if (panel.adaptiveItemDropBonusOffButton != null) panel.adaptiveItemDropBonusOffButton.gameObject.SetActive(visible);
            if (!visible)
            {
                if (panel.adaptiveItemDropBonusSelectedButtonObj != null) panel.adaptiveItemDropBonusSelectedButtonObj.SetActive(false);
                if (panel.adaptiveItemDropBonusEnabledMessageObj != null) panel.adaptiveItemDropBonusEnabledMessageObj.SetActive(false);
                if (panel.adaptiveItemDropBonusSelectLimitMessageObj != null) panel.adaptiveItemDropBonusSelectLimitMessageObj.SetActive(false);
            }
        }

        /// <summary>
        /// 換掉高塔水果（伺服器）：清單最後 N 顆拿掉並扣權重，接上新的並加權重，更新 N。
        /// </summary>
        private static void ReplaceTowerFruits(PlayerAvatar player, List<KeyValuePair<string, int>> newFruits)
        {
            PlayerSpawner spawner = player != null ? player.spawner : null;
            GridInventory inventory = player != null ? player.Inventory : null;
            if (spawner == null || inventory == null || SaveManager.CurrentRun == null) return;

            List<GridInventory.ItemDropBonusData> oldFruits = TowerFruits(spawner);
            var touched = new HashSet<string>(oldFruits.Select(f => f.categoryName).Concat(newFruits.Select(f => f.Key)));
            var before = touched.ToDictionary(c => c, c => inventory.itemDropBonusByCategory.TryGetValue(c, out int b) ? b : 0);

            for (int i = 0; i < oldFruits.Count; i++)
            {
                GridInventory.ItemDropBonusData last = spawner.consumeFruitSkewerBonus[spawner.consumeFruitSkewerBonus.Count - 1];
                spawner.consumeFruitSkewerBonus.RemoveAt(spawner.consumeFruitSkewerBonus.Count - 1);
                inventory.AddItemDropWeight(new GridInventory.ItemDropBonusData { categoryName = last.categoryName, weight = -last.weight });
            }
            foreach (var f in newFruits)
            {
                var data = new GridInventory.ItemDropBonusData { categoryName = f.Key, weight = f.Value };
                spawner.consumeFruitSkewerBonus.Add(data);
                inventory.AddItemDropWeight(data);
            }
            SaveManager.CurrentRun.SetInt(TowerFruitKey(spawner), newFruits.Count);

            Plugin.Log.LogInfo($"[FruitTest] tower fruits: {FruitText(oldFruits)} -> {FruitText(newFruits.Select(f => new GridInventory.ItemDropBonusData { categoryName = f.Key, weight = f.Value }).ToList())}" +
                               $" (list now {spawner.consumeFruitSkewerBonus.Count}, tower N={newFruits.Count})");
            foreach (string c in touched)
            {
                int after = inventory.itemDropBonusByCategory.TryGetValue(c, out int a) ? a : 0;
                if (after == before[c]) continue;
                Plugin.Log.LogInfo($"[FruitTest]   {c}: bonus {before[c]} -> {after}, drop weight now {inventory.GetCurrentCategoryItemDropWeight(c, 0, false, false, true)}");
            }
        }

        /// <summary>
        /// 測試（DebugTools，F4）：找記憶體裡所有的水果攤（FruitSkewerSelector），看能不能複製到營地。
        /// FindObjectsOfTypeAll 也會找到沒啟用的物件和已載入的預製物（預製物的場景無效）。
        /// </summary>
        private static void DumpFruitStands()
        {
            try
            {
                FruitSkewerSelector[] all = Resources.FindObjectsOfTypeAll<FruitSkewerSelector>();
                Plugin.Log.LogInfo($"[FruitTest] FruitSkewerSelector found: {all.Length}");
                foreach (FruitSkewerSelector s in all)
                {
                    GameObject go = s.gameObject;
                    Transform root = go.transform.root;
                    string scene = go.scene.IsValid() ? $"scene '{go.scene.name}'" : "PREFAB/asset (no scene)";
                    string path = go.name;
                    for (Transform t = go.transform.parent; t != null; t = t.parent) path = t.name + "/" + path;
                    string comps = string.Join(", ", go.GetComponents<Component>().Where(c => c != null).Select(c => c.GetType().Name));
                    string rootComps = root != go.transform
                        ? string.Join(", ", root.GetComponents<Component>().Where(c => c != null).Select(c => c.GetType().Name))
                        : "(same)";
                    Interactable interactable = go.GetComponentInParent<Interactable>(true) ?? go.GetComponentInChildren<Interactable>(true);
                    Plugin.Log.LogInfo($"[FruitTest]   {path} | {scene} | active={go.activeInHierarchy} | " +
                                       $"net={(go.GetComponentInParent<NetworkIdentity>(true) != null)} | " +
                                       $"interactable={(interactable != null ? interactable.gameObject.name + " (" + interactable.GetType().Name + ")" : "none")}");
                    Plugin.Log.LogInfo($"[FruitTest]     components: {comps}");
                    Plugin.Log.LogInfo($"[FruitTest]     root '{root.name}' components: {rootComps}, children: {root.childCount}");
                }
                ShowMessage($"FruitTest: {all.Length} fruit stand(s), see log");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[FruitTest] dump fruit stands failed: {e}");
            }
        }

        private static string FruitText(List<GridInventory.ItemDropBonusData> fruits) =>
            fruits.Count == 0 ? "(none)" : string.Join(", ", fruits.Select(f => $"{f.categoryName}{(f.weight > 0 ? "+" : "")}{f.weight}"));
    }
}

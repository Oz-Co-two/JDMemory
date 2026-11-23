using System;
using System.Collections.Generic;

namespace JDMemory.Core
{
    /// <summary>どこから始まったプレイか</summary>
    internal enum PlayMode
    {
        /// <summary>ソロ・練習（プレイボタン）</summary>
        Solo,
        /// <summary>ゲーム本来のマルチ（MultiplayerCore を使うものも含む）</summary>
        Multiplayer,
        /// <summary>BeatSaberPlus の Multiplayer+（ゲームにはソロの形で曲を始めさせる）</summary>
        MultiplayerPlus,
    }

    /// <summary>今回のプレイ（ソロ・練習・マルチ）の情報</summary>
    internal sealed class PlayContext
    {
        public MapSelection Selection;
        public PlayMode Mode;
        public bool Practice;

        /// <summary>JDMemory が適用する JD（オフのときは null）</summary>
        public float? DesiredJD;

        /// <summary>ゲーム側でレベルの準備が始まったか（譜面が一致したときだけ true）</summary>
        public bool Initialized;
        public float Speed = 1f;

        public bool Applied;
        public float ActualJD;
        public float ActualNJS;

        public int MultipliedScore;
        public int MaxMultipliedScore;
    }

    /// <summary>
    /// 選択中の譜面・今回の値・プレイ中の情報をまとめて持つ。
    /// すべて Unity のメインスレッドから呼ばれる前提。
    /// </summary>
    internal static class PlayState
    {
        private static readonly Dictionary<string, float> PendingJD = new Dictionary<string, float>();

        internal static MapSelection Selected { get; private set; }
        internal static PlayContext Current { get; private set; }

        /// <summary>Multiplayer+ が曲を始めようとしている最中（次のソロ形式のレベル準備を Multiplayer+ の曲として扱う）</summary>
        internal static bool MultiplayerPlusStarting { get; set; }

        /// <summary>自分のレーンのノーツを出す準備の最中（ゲーム本来のマルチで、他の人のレーンと見分けるため）</summary>
        internal static bool InLocalSpawnSetup { get; set; }

        internal static event Action SelectionChanged;
        internal static event Action HistoryChanged;

        /// <summary>Multiplayer+ の部屋に入っているか</summary>
        internal static bool InMultiplayerPlusRoom { get; private set; }

        /// <summary>Multiplayer+ の部屋で選ばれている譜面（まだ無い・手元に無い時は null）</summary>
        internal static MapSelection RoomSelection { get; private set; }

        /// <summary>RoomSelection が null の時に、タブに出す説明</summary>
        internal static string RoomStatus { get; private set; } = "";

        /// <summary>RoomSelection が何の曲か（ホストが選んだ曲／自分が選んだ曲（投票）／部屋の曲）</summary>
        internal static string RoomSelectionLabel { get; private set; } = "";

        internal static void SetMultiplayerPlusRoom(bool inRoom, MapSelection selection, string status, string label)
        {
            if (!inRoom)
            {
                selection = null;
                status = "";
                label = "";
            }
            status ??= "";
            label ??= "";
            bool changed = inRoom != InMultiplayerPlusRoom
                           || selection?.KeyString != RoomSelection?.KeyString
                           || status != RoomStatus
                           || label != RoomSelectionLabel;
            if (changed)
            {
                if (inRoom != InMultiplayerPlusRoom)
                {
                    Plugin.Log.Info(inRoom ? "Multiplayer+ の部屋に入りました" : "Multiplayer+ の部屋を出ました");
                }
                if (inRoom)
                {
                    Plugin.Log.Info(selection != null
                        ? $"Multiplayer+ {label}: {selection.KeyString} ({selection.SongName} [{selection.DifficultyLabel}])"
                        : $"Multiplayer+ {label}: なし（{status}）");
                }
            }
            InMultiplayerPlusRoom = inRoom;
            RoomSelection = selection;
            RoomStatus = status;
            RoomSelectionLabel = label;
            if (changed)
            {
                SelectionChanged?.Invoke();
            }
        }

        /// <summary>メニューを作り直す時など。知らせは出さない</summary>
        internal static void ResetMultiplayerPlusRoom()
        {
            InMultiplayerPlusRoom = false;
            RoomSelection = null;
            RoomStatus = "";
            RoomSelectionLabel = "";
        }

        internal static void SetSelected(MapSelection selection)
        {
            if (selection == null)
            {
                return;
            }
            Selected = selection;
            SelectionChanged?.Invoke();
        }

        /// <summary>今回の JD がどこから来たか</summary>
        internal enum JDSource
        {
            /// <summary>この譜面用にスライダーで調整した値</summary>
            Adjusted,
            /// <summary>この譜面で前回遊んだ値</summary>
            History,
            /// <summary>デフォルト設定の値（未プレイの譜面）</summary>
            Default,
            /// <summary>譜面の初期値（未プレイでデフォルトがオフ）</summary>
            MapOriginal,
        }

        internal static JDSource GetJDSource(MapSelection selection)
        {
            if (PendingJD.ContainsKey(selection.KeyString))
            {
                return JDSource.Adjusted;
            }
            if (HistoryStore.Instance?.Get(selection.KeyString)?.LastJD != null)
            {
                return JDSource.History;
            }
            return PluginConfig.Instance.UseDefault ? JDSource.Default : JDSource.MapOriginal;
        }

        /// <summary>この譜面で今回使う JD</summary>
        internal static float GetJD(MapSelection selection)
        {
            switch (GetJDSource(selection))
            {
                case JDSource.Adjusted:
                    return PendingJD[selection.KeyString];
                case JDSource.History:
                    return HistoryStore.Instance.Get(selection.KeyString).LastJD.Value;
                case JDSource.Default:
                    return DefaultJD(selection);
                default:
                    return selection.OriginalJD;
            }
        }

        /// <summary>デフォルト設定をこの譜面に当てはめた JD（RT 基準なら NJS から換算）</summary>
        internal static float DefaultJD(MapSelection selection)
        {
            var config = PluginConfig.Instance;
            return config.DefaultMode == 0
                ? config.DefaultJD
                : JumpMath.ToJumpDistance(config.DefaultRT, selection.Njs);
        }

        internal static void SetJD(MapSelection selection, float jumpDistance)
        {
            PendingJD[selection.KeyString] = jumpDistance;
        }

        /// <summary>ソロ・練習でプレイボタンが押された（リザルトからのリトライも含む）</summary>
        internal static void BeginPlay(bool practice)
        {
            var selection = Selected;
            if (selection == null)
            {
                Current = null;
                return;
            }

            float? desired = null;
            if (PluginConfig.Instance.Enabled)
            {
                desired = Math.Max(GetJD(selection), selection.MinJD);
            }

            Current = new PlayContext
            {
                Selection = selection,
                Mode = PlayMode.Solo,
                Practice = practice,
                DesiredJD = desired,
            };
            Plugin.Log.Debug($"BeginPlay {selection.KeyString} practice={practice} desired={desired} ({GetJDSource(selection)})");
        }

        /// <summary>
        /// マルチの曲が始まる（ゲーム本来のマルチ・Multiplayer+）。
        /// 値はここ（曲の準備の時点）で決めるので、ロビーや曲選びの画面のどこで調整しても、その時の値が入る。
        /// </summary>
        private static void BeginMultiplayer(MapSelection selection, PlayMode mode, float speed)
        {
            if (selection == null)
            {
                Current = null;
                return;
            }

            var config = PluginConfig.Instance;
            float? desired = null;
            if (config.Enabled && config.UseInMultiplayer)
            {
                desired = Math.Max(GetJD(selection), selection.MinJD);
            }

            Current = new PlayContext
            {
                Selection = selection,
                Mode = mode,
                DesiredJD = desired,
                Speed = speed,
                Initialized = true,
            };
            Plugin.Log.Info($"{mode} level {selection.KeyString} desired={desired?.ToString("0.00") ?? "-"} ({GetJDSource(selection)}) speed={speed}");
        }

        /// <summary>ゲーム本来のマルチで、レベルの準備が始まった</summary>
        internal static void OnMultiplayerLevelInit(MultiplayerLevelScenesTransitionSetupDataSO setupData, GameplayModifiers modifiers)
        {
            BeginMultiplayer(MapSelection.Create(setupData.beatmapKey, setupData.beatmapLevel), PlayMode.Multiplayer,
                modifiers?.songSpeedMul ?? 1f);
        }

        /// <summary>ゲーム側でレベルの準備が始まった（ソロ・練習・Multiplayer+）</summary>
        internal static void OnStandardLevelInit(StandardLevelScenesTransitionSetupDataSO setupData)
        {
            if (MultiplayerPlusStarting)
            {
                MultiplayerPlusStarting = false;
                BeginMultiplayer(MapSelection.Create(setupData.beatmapKey, setupData.beatmapLevel), PlayMode.MultiplayerPlus,
                    setupData.gameplayModifiers?.songSpeedMul ?? 1f);
                return;
            }

            var current = Current;
            if (current == null)
            {
                return;
            }
            if (current.Mode != PlayMode.Solo)
            {
                // 前のマルチの曲の情報が残っている（切断などで終わりを受け取れなかった）
                Plugin.Log.Debug("Stale multiplayer context; ignoring this level");
                Current = null;
                return;
            }

            string key = MapSelection.MakeKeyString(setupData.beatmapKey);
            if (key != current.Selection.KeyString)
            {
                // リプレイ再生など、プレイボタン以外から始まったもの
                Plugin.Log.Debug($"Level init for another map ({key}); ignoring");
                Current = null;
                return;
            }

            current.Practice = setupData.practiceSettings != null;
            current.Speed = setupData.practiceSettings != null
                ? setupData.practiceSettings.songSpeedMul
                : setupData.gameplayModifiers?.songSpeedMul ?? 1f;
            current.Initialized = true;
        }

        /// <summary>キャンペーンなど対象外のレベルが始まった</summary>
        internal static void OnOtherLevelInit()
        {
            Current = null;
        }

        /// <summary>ゲーム本来のマルチのレベルが終わった（途中参加・見学・切断は記録しない）</summary>
        internal static void OnMultiplayerLevelFinished(MultiplayerResultsData resultsData)
        {
            var current = Current;
            if (current == null || current.Mode != PlayMode.Multiplayer)
            {
                return;
            }
            // マルチにやり直しは無いので、ここで終わり
            Current = null;

            var mp = resultsData?.localPlayerResultData?.multiplayerLevelCompletionResults;
            var results = mp?.levelCompletionResults;
            if (mp == null || results == null
                || mp.playerLevelEndState == MultiplayerLevelCompletionResults.MultiplayerPlayerLevelEndState.NotStarted)
            {
                Plugin.Log.Debug("Multiplayer level without local results; not recording");
                return;
            }

            string result;
            switch (mp.playerLevelEndReason)
            {
                case MultiplayerLevelCompletionResults.MultiplayerPlayerLevelEndReason.Cleared:
                    result = "Cleared";
                    break;
                case MultiplayerLevelCompletionResults.MultiplayerPlayerLevelEndReason.Failed:
                    result = "Failed";
                    break;
                case MultiplayerLevelCompletionResults.MultiplayerPlayerLevelEndReason.GivenUp:
                case MultiplayerLevelCompletionResults.MultiplayerPlayerLevelEndReason.Quit:
                case MultiplayerLevelCompletionResults.MultiplayerPlayerLevelEndReason.HostEndedLevel:
                    result = "Quit";
                    break;
                default:
                    // 見学していた・始められなかった・終わってから入った
                    Plugin.Log.Debug($"Multiplayer end reason {mp.playerLevelEndReason}; not recording");
                    return;
            }

            Record(current, results, result);
        }

        /// <summary>ゲーム本来のマルチで切断された（記録しない）</summary>
        internal static void OnMultiplayerDisconnected()
        {
            if (Current?.Mode == PlayMode.Multiplayer)
            {
                Current = null;
            }
        }

        internal static void OnScoreChanged(int multipliedScore, int maxMultipliedScore)
        {
            var current = Current;
            if (current == null || !current.Initialized)
            {
                return;
            }
            current.MultipliedScore = multipliedScore;
            current.MaxMultipliedScore = maxMultipliedScore;
        }

        internal static void OnLevelFinished(LevelCompletionResults results)
        {
            var current = Current;
            if (current == null || !current.Initialized || results == null)
            {
                return;
            }

            string result;
            if (results.levelEndStateType == LevelCompletionResults.LevelEndStateType.Cleared)
            {
                result = "Cleared";
            }
            else if (results.levelEndStateType == LevelCompletionResults.LevelEndStateType.Failed)
            {
                result = "Failed";
            }
            else if (results.levelEndAction == LevelCompletionResults.LevelEndAction.Restart)
            {
                result = "Restart";
            }
            else
            {
                result = "Quit";
            }

            bool restart = results.levelEndAction == LevelCompletionResults.LevelEndAction.Restart;

            bool recorded = Record(current, results, result);
            ResetAfterFinish(current, restart);
            if (recorded)
            {
                HistoryChanged?.Invoke();
            }
        }

        /// <summary>結果を履歴に残す（残したら true）</summary>
        private static bool Record(PlayContext current, LevelCompletionResults results, string result)
        {
            // ノーツを1つも処理していない（すぐやめた・すぐやり直した）ものは残さない
            if (current.MaxMultipliedScore <= 0 && result != "Cleared")
            {
                Plugin.Log.Debug("No notes played; not recording");
                return false;
            }

            var selection = current.Selection;
            float njs = current.ActualNJS > 0.01f ? current.ActualNJS : selection.Njs;
            float jd = current.ActualJD > 0.01f ? current.ActualJD : (current.DesiredJD ?? selection.OriginalJD);

            var entry = new HistoryEntry
            {
                Time = DateTime.Now,
                JD = (float)Math.Round(jd, 2),
                RT = (float)Math.Round(JumpMath.ToReactionTime(jd, njs), 0),
                NJS = njs,
                OriginalJD = (float)Math.Round(selection.OriginalJD, 2),
                Speed = current.Speed,
                Practice = current.Practice,
                Mode = ModeLabel(current.Mode),
                Applied = current.Applied,
                Result = result,
                Accuracy = current.MaxMultipliedScore > 0
                    ? (float?)Math.Round(100.0 * results.multipliedScore / current.MaxMultipliedScore, 2)
                    : null,
                Misses = results.missedCount + results.badCutsCount,
                EndTime = results.endSongTime,
                SongDuration = selection.Level != null ? selection.Level.songDuration : 0f,
            };

            HistoryStore.Instance?.Add(selection, entry);
            PendingJD.Remove(selection.KeyString);
            Plugin.Log.Info($"Recorded {selection.SongName} [{selection.DifficultyLabel}] JD {entry.JD} RT {entry.RT} {result} {entry.Accuracy}% ({current.Mode})");
            return true;
        }

        /// <summary>履歴に残す遊び方の印（ソロは付けない）</summary>
        private static string ModeLabel(PlayMode mode)
        {
            switch (mode)
            {
                case PlayMode.Multiplayer:
                    return HistoryEntry.ModeMultiplayer;
                case PlayMode.MultiplayerPlus:
                    return HistoryEntry.ModeMultiplayerPlus;
                default:
                    return null;
            }
        }

        private static void ResetAfterFinish(PlayContext current, bool restart)
        {
            if (restart)
            {
                // やり直しはそのまま同じ設定で続ける
                current.MultipliedScore = 0;
                current.MaxMultipliedScore = 0;
                current.Applied = false;
                current.ActualJD = 0f;
            }
            else
            {
                Current = null;
            }
        }
    }
}

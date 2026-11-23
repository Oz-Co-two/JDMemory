using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using JDMemory.Core;

namespace JDMemory.Patches
{
    /// <summary>
    /// ソロ・練習のプレイ開始（プレイボタン、練習のプレイボタン、リザルトからのリトライ）。
    /// リプレイ再生はここを通らないので、記録の対象外になる。
    /// </summary>
    [HarmonyPatch(typeof(SinglePlayerLevelSelectionFlowCoordinator), nameof(SinglePlayerLevelSelectionFlowCoordinator.StartLevel))]
    internal static class StartLevelPatch
    {
        private static void Prefix(bool practice)
        {
            try
            {
                PlayState.BeginPlay(practice);
            }
            catch (Exception e)
            {
                Plugin.Log.Error(e);
            }
        }
    }

    /// <summary>ソロ・練習のレベル準備。譜面が一致するか確かめ、曲の速さを記録する。</summary>
    [HarmonyPatch]
    internal static class StandardLevelInitPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            return AccessTools.GetDeclaredMethods(typeof(StandardLevelScenesTransitionSetupDataSO))
                .Where(m => m.Name == nameof(StandardLevelScenesTransitionSetupDataSO.Init));
        }

        private static void Postfix(StandardLevelScenesTransitionSetupDataSO __instance)
        {
            try
            {
                PlayState.OnStandardLevelInit(__instance);
            }
            catch (Exception e)
            {
                Plugin.Log.Error(e);
            }
        }
    }

    /// <summary>キャンペーンが始まったら対象外にする</summary>
    [HarmonyPatch]
    internal static class OtherLevelInitPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            return AccessTools.GetDeclaredMethods(typeof(MissionLevelScenesTransitionSetupDataSO))
                .Where(m => m.Name == "Init");
        }

        private static void Postfix()
        {
            PlayState.OnOtherLevelInit();
        }
    }

    /// <summary>
    /// ゲーム本来のマルチのレベル準備（ロビーで Start → カウントダウンの後）。
    /// 遊ぶ譜面はホストが選ぶので、自分の曲選択画面ではなくここで受け取る。
    /// MultiplayerCore などが譜面を差し替えた後の値を読めるよう、Postfix で __instance から読む。
    /// </summary>
    [HarmonyPatch]
    internal static class MultiplayerLevelInitPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            return AccessTools.GetDeclaredMethods(typeof(MultiplayerLevelScenesTransitionSetupDataSO))
                .Where(m => m.Name == nameof(MultiplayerLevelScenesTransitionSetupDataSO.Init));
        }

        private static void Postfix(MultiplayerLevelScenesTransitionSetupDataSO __instance, object[] __args)
        {
            try
            {
                var modifiers = __args?.OfType<GameplayModifiers>().FirstOrDefault();
                PlayState.OnMultiplayerLevelInit(__instance, modifiers);
            }
            catch (Exception e)
            {
                Plugin.Log.Error(e);
            }
        }
    }

    /// <summary>ゲーム本来のマルチのレベル終了（全員の結果がそろった時）</summary>
    [HarmonyPatch(typeof(MultiplayerLevelScenesTransitionSetupDataSO), nameof(MultiplayerLevelScenesTransitionSetupDataSO.Finish))]
    internal static class MultiplayerLevelFinishPatch
    {
        private static void Prefix(MultiplayerResultsData resultsData)
        {
            try
            {
                PlayState.OnMultiplayerLevelFinished(resultsData);
            }
            catch (Exception e)
            {
                Plugin.Log.Error(e);
            }
        }
    }

    /// <summary>ゲーム本来のマルチで切断されて終わった</summary>
    [HarmonyPatch(typeof(MultiplayerLevelScenesTransitionSetupDataSO), nameof(MultiplayerLevelScenesTransitionSetupDataSO.FinishWithDisconnect))]
    internal static class MultiplayerLevelDisconnectPatch
    {
        private static void Prefix()
        {
            PlayState.OnMultiplayerDisconnected();
        }
    }

    /// <summary>
    /// 自分のレーンのノーツを出す準備。ここから JD を決める処理が呼ばれる。
    /// マルチでは他の人のレーンも別の所（MultiplayerConnectedPlayerBeatmapObjectManager）から
    /// 同じ処理を呼ぶので、自分のレーンだけ JD を変えるために「ここの最中か」を覚えておく。
    /// </summary>
    [HarmonyPatch(typeof(BeatmapObjectSpawnController), "Start")]
    internal static class LocalSpawnSetupPatch
    {
        private static void Prefix()
        {
            PlayState.InLocalSpawnSetup = true;
        }

        private static void Finalizer()
        {
            PlayState.InLocalSpawnSetup = false;
        }
    }

    /// <summary>
    /// BeatSaberPlus の Multiplayer+ は、ChatPlexSDK の Levels.StartBeatmapLevel を通して
    /// ソロと同じ形（gameMode も "Solo"）で曲を始める。呼び出し元が Multiplayer+ の時だけ、
    /// 次のレベル準備を Multiplayer+ の曲として扱う（BS+ が入っていなければこの割り込みは付けない）。
    /// </summary>
    [HarmonyPatch]
    internal static class MultiplayerPlusStartPatch
    {
        private const string MultiplayerPlusAssembly = Interop.MultiplayerPlusRoom.AssemblyName;

        private static IEnumerable<MethodBase> Targets()
        {
            // Multiplayer+ が入っていなければ付けない（ChatPlexSDK だけ入っている人にも影響しない）
            if (!Interop.MultiplayerPlusRoom.IsInstalled)
            {
                return Enumerable.Empty<MethodBase>();
            }
            var type = Interop.MultiplayerPlusRoom.FindAssembly("ChatPlexSDK_BS")?.GetType("CP_SDK_BS.Game.Levels");
            return type == null
                ? Enumerable.Empty<MethodBase>()
                : AccessTools.GetDeclaredMethods(type).Where(m => m.Name == "StartBeatmapLevel");
        }

        private static bool Prepare()
        {
            return Targets().Any();
        }

        private static IEnumerable<MethodBase> TargetMethods()
        {
            var targets = Targets().ToList();
            Plugin.Log.Info($"BeatSaberPlus Multiplayer+ に対応します（ChatPlexSDK の StartBeatmapLevel {targets.Count} 件）");
            return targets;
        }

        private static void Prefix()
        {
            try
            {
                if (CalledFromMultiplayerPlus())
                {
                    PlayState.MultiplayerPlusStarting = true;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.Error(e);
            }
        }

        private static void Finalizer()
        {
            PlayState.MultiplayerPlusStarting = false;
        }

        private static bool CalledFromMultiplayerPlus()
        {
            var frames = new System.Diagnostics.StackTrace(false).GetFrames();
            if (frames == null)
            {
                return false;
            }
            foreach (var frame in frames)
            {
                var type = frame?.GetMethod()?.DeclaringType;
                if (type != null && type.Assembly.GetName().Name == MultiplayerPlusAssembly)
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// ノーツの出現位置を決める処理。ここでオフセットを書き換えて JD を変える。
    /// 他のMOD（JDFixer など）より後に動くようにして、JDMemory の値を優先する。
    /// </summary>
    [HarmonyPatch(typeof(VariableMovementDataProvider), nameof(VariableMovementDataProvider.Init))]
    internal static class VariableMovementDataProviderPatch
    {
        [HarmonyPriority(Priority.Last)]
        private static void Prefix(
            float startHalfJumpDurationInBeats,
            float maxHalfJumpDistance,
            float noteJumpMovementSpeed,
            float bpm,
            ref BeatmapObjectSpawnMovementData.NoteJumpValueType noteJumpValueType,
            ref float noteJumpValue)
        {
            try
            {
                var current = PlayState.Current;
                if (current == null || !current.Initialized || current.DesiredJD == null || !IsOwnLane(current))
                {
                    return;
                }
                if (noteJumpMovementSpeed <= 0.01f || bpm <= 0f)
                {
                    Plugin.Log.Warn($"Unexpected NJS/BPM ({noteJumpMovementSpeed}/{bpm}); leaving JD unchanged");
                    return;
                }

                float offset = JumpMath.OffsetForJumpDistance(bpm, noteJumpMovementSpeed, current.DesiredJD.Value,
                    startHalfJumpDurationInBeats, maxHalfJumpDistance);

                noteJumpValueType = BeatmapObjectSpawnMovementData.NoteJumpValueType.BeatOffset;
                noteJumpValue = offset;
                current.Applied = true;
            }
            catch (Exception e)
            {
                Plugin.Log.Error(e);
            }
        }

        private static void Postfix(VariableMovementDataProvider __instance, float noteJumpMovementSpeed)
        {
            try
            {
                var current = PlayState.Current;
                if (current == null || !current.Initialized || !IsOwnLane(current))
                {
                    return;
                }
                current.ActualNJS = noteJumpMovementSpeed;
                current.ActualJD = __instance.jumpDistance;
                Plugin.Log.Info($"JD desired={current.DesiredJD?.ToString("0.00") ?? "-"} actual={current.ActualJD:0.00} NJS={noteJumpMovementSpeed} applied={current.Applied} ({current.Mode})");
            }
            catch (Exception e)
            {
                Plugin.Log.Error(e);
            }
        }

        /// <summary>
        /// 自分のレーンか。ゲーム本来のマルチでは他の人のレーンでも同じ処理が動くので、
        /// 自分のノーツを出す準備（BeatmapObjectSpawnController.Start）の最中だけを対象にする。
        /// ソロ・Multiplayer+ には他の人のレーンが無いので、これまでどおり。
        /// </summary>
        private static bool IsOwnLane(PlayContext current)
        {
            return current.Mode != PlayMode.Multiplayer || PlayState.InLocalSpawnSetup;
        }
    }

    /// <summary>
    /// ソロ・練習のレベル終了（クリア・失敗・中断・やり直し）。
    /// 終了後の処理でリトライが始まる前に記録したいので Prefix にする。
    /// </summary>
    [HarmonyPatch(typeof(StandardLevelScenesTransitionSetupDataSO), nameof(StandardLevelScenesTransitionSetupDataSO.Finish))]
    internal static class StandardLevelFinishPatch
    {
        private static void Prefix(LevelCompletionResults levelCompletionResults)
        {
            try
            {
                PlayState.OnLevelFinished(levelCompletionResults);
            }
            catch (Exception e)
            {
                Plugin.Log.Error(e);
            }
        }
    }
}

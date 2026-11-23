using System;
using System.Linq;
using System.Reflection;

namespace JDMemory.Interop
{
    /// <summary>部屋で選ばれている曲（Multiplayer+ の Network.Types.Level の中身）</summary>
    internal struct MultiplayerPlusRoomInfo
    {
        public string LevelId;
        /// <summary>モードの名前（BeatmapCharacteristicSO.serializedName）</summary>
        public string Characteristic;
        /// <summary>BeatmapDifficulty の番号</summary>
        public int Difficulty;
        /// <summary>部屋の状態（1: 曲選び中 / 2: 準備 / 3: プレイ中 / 4: 結果）</summary>
        public int State;

        public bool HasLevel => !string.IsNullOrEmpty(LevelId) && !string.IsNullOrEmpty(Characteristic);
        public string Signature => $"{LevelId}|{Characteristic}|{Difficulty}";
    }

    /// <summary>
    /// BeatSaberPlus の Multiplayer+ の部屋の情報を読む（読むだけ。Multiplayer+ の動きには手を出さない）。
    /// Multiplayer+ は参照せず、名前で探す。見つからない・形が変わった時は「使えない」になり、JDMemory の他の機能は普段どおり動く。
    /// NetworkManager.RoomData は、部屋に入っている間だけ null 以外（部屋を出ると接続ごと閉じて null に戻る）。
    /// </summary>
    internal static class MultiplayerPlusRoom
    {
        internal const string AssemblyName = "BeatSaberPlus_Multiplayer";
        private const string SdkAssemblyName = "ChatPlexSDK_BS";

        private const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static bool _resolved;
        private static bool _available;
        private static MethodInfo _getRoomData;
        private static FieldInfo _selectedLevel;
        private static FieldInfo _state;
        private static MethodInfo _levelId;
        private static MethodInfo _characteristic;
        private static MethodInfo _difficulty;
        private static MethodInfo _tryGetLevel;

        /// <summary>Multiplayer+ が入っているか（DLL が読み込まれているか）</summary>
        internal static bool IsInstalled => FindAssembly(AssemblyName) != null;

        /// <summary>部屋の情報を読めるか</summary>
        internal static bool Available => Resolve();

        internal static Assembly FindAssembly(string name)
        {
            return AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == name);
        }

        private static bool Resolve()
        {
            if (_resolved)
            {
                return _available;
            }
            _resolved = true;

            var assembly = FindAssembly(AssemblyName);
            if (assembly == null)
            {
                return false;
            }

            var networkManager = assembly.GetType("BeatSaberPlus_Multiplayer.Network.NetworkManager");
            var roomData = assembly.GetType("BeatSaberPlus_Multiplayer.Network.Types.RoomData");
            var level = assembly.GetType("BeatSaberPlus_Multiplayer.Network.Types.Level");

            _getRoomData = networkManager?.GetMethod("get_RoomData", AnyStatic, null, Type.EmptyTypes, null);
            _selectedLevel = roomData?.GetField("SelectedLevel", AnyInstance);
            _state = roomData?.GetField("State", AnyInstance);
            _levelId = level?.GetMethod("get_LevelID", AnyInstance, null, Type.EmptyTypes, null);
            _characteristic = level?.GetMethod("get_CharacteristicSO", AnyInstance, null, Type.EmptyTypes, null);
            _difficulty = level?.GetMethod("get_Diff", AnyInstance, null, Type.EmptyTypes, null);

            // Multiplayer+ と同じ方法で手元の曲を探す（無ければゲームの BeatmapLevelsModel で探す）
            var levels = FindAssembly(SdkAssemblyName)?.GetType("CP_SDK_BS.Game.Levels");
            _tryGetLevel = levels?.GetMethod("TryGetBeatmapLevelForLevelID", AnyStatic, null,
                new[] { typeof(string), typeof(BeatmapLevel).MakeByRefType() }, null);

            _available = _getRoomData != null && _selectedLevel != null && _state != null
                         && _levelId != null && _characteristic != null && _difficulty != null;
            if (_available)
            {
                Plugin.Log.Info("Multiplayer+ の部屋の情報を読めます（部屋の中に JDMemory のタブを出します）");
            }
            else
            {
                Plugin.Log.Warn("Multiplayer+ は入っていますが、部屋の情報の形が想定と違うため、部屋の中のタブは使えません");
            }
            return _available;
        }

        /// <summary>部屋に入っていれば true と、その部屋で選ばれている曲</summary>
        internal static bool TryRead(out MultiplayerPlusRoomInfo info)
        {
            info = default;
            if (!Resolve())
            {
                return false;
            }
            object room = _getRoomData.Invoke(null, null);
            if (room == null)
            {
                return false;
            }

            object level = _selectedLevel.GetValue(room); // 構造体なので箱に入ったコピー
            info.State = Convert.ToInt32(_state.GetValue(room));
            if (level != null)
            {
                info.LevelId = _levelId.Invoke(level, null) as string;
                info.Characteristic = _characteristic.Invoke(level, null) as string;
                info.Difficulty = Convert.ToInt32(_difficulty.Invoke(level, null));
            }
            return true;
        }

        /// <summary>手元の曲を探す（まだ無ければ null）</summary>
        internal static BeatmapLevel FindLevel(string levelId, BeatmapLevelsModel levelsModel)
        {
            if (_tryGetLevel != null)
            {
                var args = new object[] { levelId, null };
                if (_tryGetLevel.Invoke(null, args) is bool found && found && args[1] is BeatmapLevel level)
                {
                    return level;
                }
            }
            return levelsModel?.GetBeatmapLevel(levelId);
        }

        /// <summary>曲の中から、部屋の曲のモード・難易度の譜面を探す</summary>
        internal static BeatmapKey? FindKey(BeatmapLevel level, MultiplayerPlusRoomInfo info)
        {
            foreach (var key in level.GetBeatmapKeys())
            {
                if (key.beatmapCharacteristic != null && key.beatmapCharacteristic.serializedName == info.Characteristic
                    && (int)key.difficulty == info.Difficulty)
                {
                    return key;
                }
            }
            return null;
        }
    }
}

using System;
using System.Linq;
using System.Reflection;

namespace JDMemory.Interop
{
    /// <summary>タブに出す曲が、部屋のどの情報から来たか</summary>
    internal enum MultiplayerPlusSongSource
    {
        /// <summary>曲選び中に、ホストが「Select」で選んだ曲（ホストのプレイヤーの情報）</summary>
        Host,
        /// <summary>投票の部屋（Democracy）で、自分が選んだ曲</summary>
        Self,
        /// <summary>Start の後（準備・プレイ中・結果）に部屋の情報に入った、実際に遊ぶ曲</summary>
        Room,
    }

    /// <summary>部屋の曲（Multiplayer+ の Network.Types.Level の中身）</summary>
    internal struct MultiplayerPlusRoomInfo
    {
        public string LevelId;
        /// <summary>モードの名前（BeatmapCharacteristicSO.serializedName）</summary>
        public string Characteristic;
        /// <summary>BeatmapDifficulty の番号</summary>
        public int Difficulty;
        /// <summary>部屋の状態（1: 曲選び中 / 2: 準備 / 3: プレイ中 / 4: 結果）</summary>
        public int State;
        public bool Democracy;
        public MultiplayerPlusSongSource Source;

        public bool HasLevel => !string.IsNullOrEmpty(LevelId) && !string.IsNullOrEmpty(Characteristic);
        public string Signature => $"{Source}|{LevelId}|{Characteristic}|{Difficulty}";
    }

    /// <summary>
    /// BeatSaberPlus の Multiplayer+ の部屋の情報を読む（読むだけ。Multiplayer+ の動きには手を出さない）。
    /// Multiplayer+ は参照せず、名前で探す。見つからない・形が変わった時は「使えない」になり、JDMemory の他の機能は普段どおり動く。
    ///
    /// Multiplayer+ の作り（6.4.2 の DLL から）:
    /// - NetworkManager.RoomData は、部屋に入っている間だけ null 以外（部屋を出ると接続ごと閉じて null に戻る）。
    /// - ホストが「Select」で曲を決めると RoomPlayerSelect で「ホストのプレイヤーの情報」の SelectedLevel が変わるだけで、
    ///   部屋の情報の SelectedLevel は Start の後（準備に入る時）に決まる。曲選び中の部屋の情報は前の曲のまま。
    /// </summary>
    internal static class MultiplayerPlusRoom
    {
        internal const string AssemblyName = "BeatSaberPlus_Multiplayer";
        private const string SdkAssemblyName = "ChatPlexSDK_BS";
        private const string CustomLevelPrefix = "custom_level_";

        private const int StateSelectingSong = 1;
        private const long FlagDemocracy = 2;

        private const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static bool _resolved;
        private static bool _available;
        private static MethodInfo _getRoomData;
        private static FieldInfo _roomSelectedLevel;
        private static FieldInfo _state;
        private static MethodInfo _levelId;
        private static MethodInfo _characteristic;
        private static MethodInfo _difficulty;

        // 曲選び中に「選ばれた曲」を読むため（無くても、部屋の曲だけで動く）
        private static FieldInfo _hostLuid;
        private static FieldInfo _roomFlags;
        private static FieldInfo _playerSelectedLevel;
        private static MethodInfo _tryGetPlayer;
        private static MethodInfo _getSelfPlayer;

        // 手元の曲を探す（エラーの行を出さない SongCore を先に使う）
        private static MethodInfo _songCoreById;
        private static MethodInfo _songCoreByHash;
        private static MethodInfo _sdkTryGetLevel;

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
            var playerData = assembly.GetType("BeatSaberPlus_Multiplayer.Network.Types.PlayerData");
            var level = assembly.GetType("BeatSaberPlus_Multiplayer.Network.Types.Level");

            _getRoomData = networkManager?.GetMethod("get_RoomData", AnyStatic, null, Type.EmptyTypes, null);
            _roomSelectedLevel = roomData?.GetField("SelectedLevel", AnyInstance);
            _state = roomData?.GetField("State", AnyInstance);
            _levelId = level?.GetMethod("get_LevelID", AnyInstance, null, Type.EmptyTypes, null);
            _characteristic = level?.GetMethod("get_CharacteristicSO", AnyInstance, null, Type.EmptyTypes, null);
            _difficulty = level?.GetMethod("get_Diff", AnyInstance, null, Type.EmptyTypes, null);

            _hostLuid = roomData?.GetField("HostLUID", AnyInstance);
            _roomFlags = roomData?.GetField("RoomFlags", AnyInstance);
            _playerSelectedLevel = playerData?.GetField("SelectedLevel", AnyInstance);
            if (playerData != null)
            {
                _tryGetPlayer = networkManager?.GetMethod("TryGetPlayer", AnyStatic, null,
                    new[] { typeof(uint), playerData.MakeByRefType() }, null);
            }
            _getSelfPlayer = networkManager?.GetMethod("get_SelfPlayer", AnyStatic, null, Type.EmptyTypes, null);

            var songCoreLoader = FindAssembly("SongCore")?.GetType("SongCore.Loader");
            _songCoreById = songCoreLoader?.GetMethod("GetLevelById", AnyStatic, null, new[] { typeof(string) }, null);
            _songCoreByHash = songCoreLoader?.GetMethod("GetLevelByHash", AnyStatic, null, new[] { typeof(string) }, null);
            var sdkLevels = FindAssembly(SdkAssemblyName)?.GetType("CP_SDK_BS.Game.Levels");
            _sdkTryGetLevel = sdkLevels?.GetMethod("TryGetBeatmapLevelForLevelID", AnyStatic, null,
                new[] { typeof(string), typeof(BeatmapLevel).MakeByRefType() }, null);

            _available = _getRoomData != null && _roomSelectedLevel != null && _state != null
                         && _levelId != null && _characteristic != null && _difficulty != null;
            bool canReadSelection = _hostLuid != null && _roomFlags != null && _playerSelectedLevel != null
                                    && _tryGetPlayer != null && _getSelfPlayer != null;
            if (_available)
            {
                Plugin.Log.Info("Multiplayer+ の部屋の情報を読めます（部屋の中に JDMemory のタブを出します）"
                                + (canReadSelection ? "" : "。ただし曲選び中の「選ばれた曲」は読めないため、Start の後の部屋の曲だけを出します"));
            }
            else
            {
                Plugin.Log.Warn("Multiplayer+ は入っていますが、部屋の情報の形が想定と違うため、部屋の中のタブは使えません");
            }
            return _available;
        }

        /// <summary>部屋に入っていれば true と、今タブに出すべき曲（曲選び中は選ばれた曲、Start の後は部屋の曲）</summary>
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

            info.State = Convert.ToInt32(_state.GetValue(room));
            info.Democracy = _roomFlags != null && (Convert.ToInt64(_roomFlags.GetValue(room)) & FlagDemocracy) != 0;

            object level = null;
            if (info.State == StateSelectingSong && _playerSelectedLevel != null && _tryGetPlayer != null)
            {
                // 曲選び中：部屋の情報はまだ前の曲なので、選ばれた曲を見る
                object player = null;
                if (info.Democracy && _getSelfPlayer != null)
                {
                    player = _getSelfPlayer.Invoke(null, null);
                    info.Source = MultiplayerPlusSongSource.Self;
                }
                if (player == null || !HasLevel(_playerSelectedLevel.GetValue(player)))
                {
                    player = GetPlayer(Convert.ToUInt32(_hostLuid.GetValue(room)));
                    info.Source = MultiplayerPlusSongSource.Host;
                }
                level = player != null ? _playerSelectedLevel.GetValue(player) : null;
            }
            else
            {
                level = _roomSelectedLevel.GetValue(room); // 構造体なので箱に入ったコピー
                info.Source = MultiplayerPlusSongSource.Room;
            }

            if (level != null)
            {
                info.LevelId = _levelId.Invoke(level, null) as string;
                info.Characteristic = _characteristic.Invoke(level, null) as string;
                info.Difficulty = Convert.ToInt32(_difficulty.Invoke(level, null));
            }
            return true;
        }

        private static object GetPlayer(uint luid)
        {
            var args = new object[] { luid, null };
            return _tryGetPlayer.Invoke(null, args) is bool found && found ? args[1] : null;
        }

        private static bool HasLevel(object level)
        {
            return level != null
                   && !string.IsNullOrEmpty(_levelId.Invoke(level, null) as string)
                   && !string.IsNullOrEmpty(_characteristic.Invoke(level, null) as string);
        }

        /// <summary>
        /// 手元の曲を探す（まだ無ければ null）。カスタム曲は SongCore、公式曲はゲームの BeatmapLevelsModel で探す。
        /// ChatPlexSDK の探し方は見つからない時にエラーの行を出すので、SongCore が無い時だけ使う
        /// （見つかるまで 1 秒ごとに探し直すため、ログを汚さないように）。
        /// </summary>
        internal static BeatmapLevel FindLevel(string levelId, BeatmapLevelsModel levelsModel)
        {
            if (string.IsNullOrEmpty(levelId))
            {
                return null;
            }

            bool custom = levelId.StartsWith(CustomLevelPrefix, StringComparison.OrdinalIgnoreCase);
            if (custom && _songCoreById != null)
            {
                if (_songCoreById.Invoke(null, new object[] { levelId }) is BeatmapLevel byId)
                {
                    return byId;
                }
                string hash = levelId.Substring(CustomLevelPrefix.Length);
                if (_songCoreByHash != null && hash.Length > 0
                    && _songCoreByHash.Invoke(null, new object[] { hash }) is BeatmapLevel byHash)
                {
                    return byHash;
                }
                return null;
            }

            if (!custom && levelsModel != null)
            {
                return levelsModel.GetBeatmapLevel(levelId);
            }

            if (_sdkTryGetLevel != null)
            {
                var args = new object[] { levelId, null };
                if (_sdkTryGetLevel.Invoke(null, args) is bool found && found && args[1] is BeatmapLevel level)
                {
                    return level;
                }
            }
            return null;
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

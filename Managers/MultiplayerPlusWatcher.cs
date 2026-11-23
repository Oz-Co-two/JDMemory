using System;
using JDMemory.Core;
using JDMemory.Interop;
using UnityEngine;
using Zenject;

namespace JDMemory.Managers
{
    /// <summary>
    /// Multiplayer+ の部屋に入っているか・部屋で選ばれている曲を、少しずつ（0.25 秒ごと）見に行く。
    /// 変わった時だけ PlayState に知らせる。曲がまだ手元に無い（ダウンロード中など）時は 1 秒ごとに探し直す。
    /// </summary>
    internal sealed class MultiplayerPlusWatcher : IInitializable, ITickable, IDisposable
    {
        private const float Interval = 0.25f;
        private const float RetryInterval = 1f;

        private readonly BeatmapLevelsModel _levelsModel;
        private bool _enabled;
        private float _nextCheck;
        private float _nextRetry;
        private string _lastSignature;
        private bool _inRoom;

        public MultiplayerPlusWatcher([InjectOptional] BeatmapLevelsModel levelsModel)
        {
            _levelsModel = levelsModel;
        }

        public void Initialize()
        {
            _enabled = MultiplayerPlusRoom.IsInstalled && MultiplayerPlusRoom.Available;
        }

        public void Dispose()
        {
            PlayState.ResetMultiplayerPlusRoom();
        }

        public void Tick()
        {
            if (!_enabled)
            {
                return;
            }
            float now = Time.unscaledTime;
            if (now < _nextCheck)
            {
                return;
            }
            _nextCheck = now + Interval;

            try
            {
                if (!MultiplayerPlusRoom.TryRead(out var room))
                {
                    if (_inRoom)
                    {
                        _inRoom = false;
                        _lastSignature = null;
                        PlayState.SetMultiplayerPlusRoom(false, null, "");
                    }
                    return;
                }

                string signature = room.HasLevel ? room.Signature : "";
                bool waitingForLevel = room.HasLevel && PlayState.RoomSelection == null;
                if (_inRoom && signature == _lastSignature && !(waitingForLevel && now >= _nextRetry))
                {
                    return;
                }
                _inRoom = true;
                _lastSignature = signature;
                _nextRetry = now + RetryInterval;

                MapSelection selection = null;
                string status;
                if (!room.HasLevel)
                {
                    status = "ホストが曲を選ぶと履歴が出ます";
                }
                else
                {
                    var level = MultiplayerPlusRoom.FindLevel(room.LevelId, _levelsModel);
                    var key = level != null ? MultiplayerPlusRoom.FindKey(level, room) : null;
                    if (level == null)
                    {
                        // ダウンロード中など。読み込みが終わると 1 秒ごとの探し直しで出る
                        status = "部屋の曲がまだ手元にありません";
                    }
                    else if (key == null)
                    {
                        status = "部屋の曲の難易度が手元にありません";
                    }
                    else
                    {
                        selection = MapSelection.Create(key.Value, level);
                        status = "";
                    }
                }
                PlayState.SetMultiplayerPlusRoom(true, selection, status);
            }
            catch (Exception e)
            {
                // 毎回同じエラーを出さないよう、以後は見に行かない（JDMemory の他の機能はそのまま）
                _enabled = false;
                Plugin.Log.Error($"Multiplayer+ の部屋の情報を読めませんでした。部屋の中のタブは使えません: {e}");
                _inRoom = false;
                PlayState.SetMultiplayerPlusRoom(false, null, "");
            }
        }
    }
}

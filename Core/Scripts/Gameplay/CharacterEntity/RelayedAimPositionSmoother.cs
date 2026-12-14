using LiteNetLibManager;
using UnityEngine;

namespace MultiplayerARPG
{
    /// <summary>
    /// <see cref="RelayedVector3Smoother"/> for an aim: its position moves in a straight line and its direction
    /// turns, from what is shown when a new aim arrives to that aim. An aim of another type than the one before
    /// (or after none) is shown at once
    /// </summary>
    public struct RelayedAimPositionSmoother
    {
        private AimPosition _to;
        private Vector3 _fromPosition;
        // Not as a DirectionVector3: that has steps of 0.01, and a turn which starts again on the way would
        // start from the step and not from what was shown
        private Vector3 _fromDirection;
        private float _startTime;
        private float _duration;

        /// <summary>
        /// Shows the aim at once: the first one, which has nowhere to come from
        /// </summary>
        public void SnapTo(AimPosition value)
        {
            _to = value;
            _fromPosition = value.position;
            _fromDirection = value.direction;
            _duration = 0f;
        }

        /// <summary>
        /// Starts to move from what is shown at `time` to the aim, to be there `duration` later
        /// </summary>
        public void MoveTo(AimPosition value, float time, float duration)
        {
            if (value.type != _to.type || value.type == AimPositionType.None)
            {
                SnapTo(value);
                return;
            }
            GetValue(time, out Vector3 position, out Vector3 direction);
            _fromPosition = position;
            _fromDirection = direction;
            _to = value;
            _startTime = time;
            _duration = duration;
        }

        public AimPosition GetValue(float time)
        {
            // Once there it is the aim itself, which a direction written again from its numbers may not be
            if (_duration <= 0f || time - _startTime >= _duration)
                return _to;
            GetValue(time, out Vector3 position, out Vector3 direction);
            AimPosition value = _to;
            value.position = position;
            if (value.type == AimPositionType.Direction)
            {
                value.direction = new DirectionVector3()
                {
                    x = (sbyte)Mathf.RoundToInt(direction.x * 100f),
                    y = (sbyte)Mathf.RoundToInt(direction.y * 100f),
                    z = (sbyte)Mathf.RoundToInt(direction.z * 100f),
                };
            }
            return value;
        }

        private void GetValue(float time, out Vector3 position, out Vector3 direction)
        {
            if (_duration <= 0f || time - _startTime >= _duration)
            {
                position = _to.position;
                direction = _to.direction;
                return;
            }
            float t = (time - _startTime) / _duration;
            position = Vector3.Lerp(_fromPosition, _to.position, t);
            direction = Vector3.Slerp(_fromDirection, _to.direction, t);
        }
    }
}

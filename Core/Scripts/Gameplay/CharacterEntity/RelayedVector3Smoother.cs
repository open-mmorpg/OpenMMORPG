using UnityEngine;

namespace MultiplayerARPG
{
    /// <summary>
    /// Shows a position which arrives a few times a second as one which moves: from what is shown when a new
    /// value arrives, in a straight line to that value, in the time until the next one is due. So what is shown
    /// is up to that long behind the latest value.
    /// It has no update of its own: it works out what to show when it is asked, with the time it is given
    /// </summary>
    public struct RelayedVector3Smoother
    {
        private Vector3 _from;
        private Vector3 _to;
        private float _startTime;
        private float _duration;

        /// <summary>
        /// Shows the value at once: the first one, which has nowhere to come from
        /// </summary>
        public void SnapTo(Vector3 value)
        {
            _from = value;
            _to = value;
            _duration = 0f;
        }

        /// <summary>
        /// Starts to move from what is shown at `time` to the value, to be there `duration` later
        /// </summary>
        public void MoveTo(Vector3 value, float time, float duration)
        {
            _from = GetValue(time);
            _to = value;
            _startTime = time;
            _duration = duration;
        }

        public Vector3 GetValue(float time)
        {
            if (_duration <= 0f || time - _startTime >= _duration)
                return _to;
            return Vector3.Lerp(_from, _to, (time - _startTime) / _duration);
        }
    }
}

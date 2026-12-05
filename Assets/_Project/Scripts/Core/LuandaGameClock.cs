using System;
using UnityEngine;

namespace Quadradinho.Core
{
    /// <summary>
    /// Tracks Luanda compressed operational time (05:00 to 20:00 across ~15 real minutes by default)
    /// and exposes rush-hour windows (07:30-10:00 and 16:00-19:00) for traffic and fuel modeling.
    /// </summary>
    public sealed class LuandaGameClock : MonoBehaviour
    {
        [SerializeField, Min(1f)]
        private float realMinutesPerOperationalDay = 15f;

        [SerializeField, Range(0f, 23.99f)]
        private float startHour = 6.5f;

        public float CurrentHour { get; private set; }
        public int DayNumber { get; private set; } = 1;

        public bool IsPeakTrafficHour =>
            (CurrentHour >= 7.5f && CurrentHour <= 10f) ||
            (CurrentHour >= 16f && CurrentHour <= 19f);

        public bool IsPost18hShift => CurrentHour >= 18f;

        public event Action<int> OnOperationalShiftEnded;

        private void Awake()
        {
            CurrentHour = startHour;
            DayNumber = 1;
        }

        private void Update()
        {
            // 15 operational hours (05:00 -> 20:00) compressed into realMinutesPerOperationalDay.
            float operationalHoursPerRealSecond = 15f / (Mathf.Max(1f, realMinutesPerOperationalDay) * 60f);
            CurrentHour += Time.deltaTime * operationalHoursPerRealSecond;

            if (CurrentHour >= 20f)
            {
                int completedDay = DayNumber;
                CurrentHour = 5f + (CurrentHour - 20f);
                DayNumber++;
                OnOperationalShiftEnded?.Invoke(completedDay);
            }
        }

        public void SetHour(float hour)
        {
            CurrentHour = Mathf.Repeat(hour, 24f);
        }

        public string FormatClock()
        {
            int hours = Mathf.FloorToInt(CurrentHour);
            int minutes = Mathf.FloorToInt((CurrentHour - hours) * 60f);
            return $"{hours:00}:{minutes:00}";
        }
    }
}

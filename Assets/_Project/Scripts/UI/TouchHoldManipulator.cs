using System;
using UnityEngine.UIElements;

namespace Quadradinho.UI
{
    /// <summary>
    /// Multi-touch safe hold manipulator for Android pedal and steering UI Toolkit buttons.
    /// Captures the specific pointerId so simultaneous steer + throttle/brake touches stay isolated.
    /// </summary>
    public sealed class TouchHoldManipulator : PointerManipulator
    {
        private const string ActiveClassName = "touch-active";
        private readonly Action<bool> _onPressedChanged;
        private int _capturedPointerId = -1;

        public TouchHoldManipulator(Action<bool> onPressedChanged)
        {
            _onPressedChanged = onPressedChanged;
        }

        protected override void RegisterCallbacksOnTarget()
        {
            target.RegisterCallback<PointerDownEvent>(OnPointerDown);
            target.RegisterCallback<PointerUpEvent>(OnPointerUp);
            target.RegisterCallback<PointerCancelEvent>(OnPointerCancel);
            target.RegisterCallback<PointerCaptureOutEvent>(OnPointerCaptureOut);
        }

        protected override void UnregisterCallbacksFromTarget()
        {
            target.UnregisterCallback<PointerDownEvent>(OnPointerDown);
            target.UnregisterCallback<PointerUpEvent>(OnPointerUp);
            target.UnregisterCallback<PointerCancelEvent>(OnPointerCancel);
            target.UnregisterCallback<PointerCaptureOutEvent>(OnPointerCaptureOut);
            ReleaseIfActive();
        }

        private void OnPointerDown(PointerDownEvent evt)
        {
            if (_capturedPointerId != -1)
            {
                return;
            }

            _capturedPointerId = evt.pointerId;
            target.CapturePointer(_capturedPointerId);
            target.AddToClassList(ActiveClassName);
            _onPressedChanged?.Invoke(true);
            evt.StopPropagation();
        }

        private void OnPointerUp(PointerUpEvent evt)
        {
            if (evt.pointerId != _capturedPointerId)
            {
                return;
            }

            ReleasePointer(_capturedPointerId);
            ReleaseIfActive();
            evt.StopPropagation();
        }

        private void OnPointerCancel(PointerCancelEvent evt)
        {
            if (evt.pointerId != _capturedPointerId)
            {
                return;
            }

            ReleasePointer(_capturedPointerId);
            ReleaseIfActive();
            evt.StopPropagation();
        }

        private void OnPointerCaptureOut(PointerCaptureOutEvent evt)
        {
            if (evt.pointerId != _capturedPointerId)
            {
                return;
            }

            ReleaseIfActive();
        }

        private void ReleasePointer(int pointerId)
        {
            if (target != null && target.HasPointerCapture(pointerId))
            {
                target.ReleasePointer(pointerId);
            }
        }

        private void ReleaseIfActive()
        {
            if (_capturedPointerId == -1)
            {
                return;
            }

            _capturedPointerId = -1;
            target?.RemoveFromClassList(ActiveClassName);
            _onPressedChanged?.Invoke(false);
        }
    }
}

using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// A SLIDER THAT ENDS WHERE THE MOUSE IS LET GO (2.1.0, the owner: Advanced Shape Transfer's viewer Weight, slid
    /// quickly from 0 to 100, stopped lower, and the body showed through the clothing). Unity's
    /// <see cref="EditorGUI.Slider(Rect, float, float, float)"/> takes its value from the drag events only; the release
    /// keeps the last one. A window that redraws slowly while the slider is dragged (the viewer moves whole meshes) gets
    /// few drag events, so a quick flick ends short of the end it was flicked to. This draws Unity's slider and, on the
    /// release, moves the value on by what the mouse moved since the last drag event, at the slider's own scale; let go
    /// past an end, the value is that end exactly.
    ///
    /// One instance per slider (it keeps the drag between events).
    /// </summary>
    internal sealed class ReleaseSlider
    {
        int _id;
        bool _dragging;
        float _startX, _startValue, _lastX, _lastValue;

        /// <summary>Unity's slider (with its number field) in <paramref name="rect"/>; the value, ended at the release.</summary>
        public float Draw(Rect rect, float value, float min, float max)
        {
            Event e = Event.current;
            EventType type = e.type;
            Vector2 mouse = e.mousePosition;
            int hotBefore = GUIUtility.hotControl;

            float result = EditorGUI.Slider(rect, value, min, max);

            // Unity's layout of EditorGUI.Slider: the track, then 5 px, then the number field.
            var track = new Rect(rect.x, rect.y, rect.width - EditorGUIUtility.fieldWidth - 5f, rect.height);
            if (type == EventType.MouseDown && hotBefore == 0 && GUIUtility.hotControl != 0 && track.Contains(mouse))
            {
                _dragging = true;
                _id = GUIUtility.hotControl;
                _startX = _lastX = mouse.x;
                _startValue = _lastValue = result;
            }
            else if (_dragging && type == EventType.MouseDrag && GUIUtility.hotControl == _id)
            {
                _lastX = mouse.x;
                _lastValue = result;
            }
            else if (_dragging && type == EventType.MouseUp && hotBefore == _id)
            {
                _dragging = false;
                float ended = ValueAtRelease(_startX, _startValue, _lastX, _lastValue, mouse.x, UsableWidth(track), min, max);
                if (!Mathf.Approximately(ended, result))
                {
                    result = ended;
                    GUI.changed = true;
                }
            }
            else if (_dragging && hotBefore != _id && GUIUtility.hotControl != _id) _dragging = false;   // let go elsewhere
            return result;
        }

        /// <summary>
        /// The value at the release: the last drag's value moved on by the mouse's move since, clamped to the ends. The
        /// scale is the drag's own (value per pixel from its start to its last event) when the drag moved far enough
        /// without reaching an end, else the track's width less the thumb, as Unity's slider counts it.
        /// </summary>
        internal static float ValueAtRelease(float startX, float startValue, float lastX, float lastValue, float releaseX,
            float usableWidth, float min, float max)
        {
            if (Mathf.Abs(releaseX - lastX) < 0.5f) return lastValue;
            float perPixel = usableWidth > 1f ? (max - min) / usableWidth : 0f;
            bool lastAtEnd = lastValue <= min || lastValue >= max;
            if (Mathf.Abs(lastX - startX) >= 20f && !lastAtEnd && !Mathf.Approximately(lastValue, startValue))
                perPixel = (lastValue - startValue) / (lastX - startX);
            if (perPixel <= 0f) return lastValue;
            return Mathf.Clamp(lastValue + (releaseX - lastX) * perPixel, min, max);
        }

        static float UsableWidth(Rect track)
        {
            GUIStyle slider = GUI.skin.horizontalSlider, thumb = GUI.skin.horizontalSliderThumb;
            float thumbSize = thumb.fixedWidth != 0f ? thumb.fixedWidth : thumb.padding.horizontal;
            return track.width - slider.padding.horizontal - thumbSize;
        }
    }
}

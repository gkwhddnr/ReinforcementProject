using UnityEngine;

namespace ReinProject.Landscape
{
    internal static class ArenaManualOverlay
    {
        private const float Margin = 12f;
        private const float Padding = 10f;
        private static GUISkin _skin;
        private static GUIStyle _label;

        internal static void Draw(string text, float preferredWidth, bool alignRight = false)
        {
            if (Screen.width <= Margin * 2f || Screen.height <= Margin * 2f)
                return;

            if (_label == null || _skin != GUI.skin)
            {
                _skin = GUI.skin;
                _label = new GUIStyle(_skin.label)
                {
                    wordWrap = true,
                    alignment = TextAnchor.UpperLeft,
                    fontSize = 14
                };
            }

            float availableWidth = Screen.width - Margin * 2f;
            float availableHeight = Screen.height - Margin * 2f;
            float width = Mathf.Clamp(availableWidth, 180f, preferredWidth);
            float textWidth = width - Padding * 2f;
            var label = new GUIContent(text);
            float textHeight = Mathf.Ceil(_label.CalcHeight(label, textWidth));
            float height = textHeight + Padding * 2f;
            float scale = Mathf.Min(1f, availableWidth / width, availableHeight / height);
            float x = alignRight ? Screen.width - Margin - width * scale : Margin;
            Matrix4x4 previous = GUI.matrix;
            GUI.matrix = previous * Matrix4x4.TRS(new Vector3(x, Margin, 0f), Quaternion.identity,
                new Vector3(scale, scale, 1f));
            try
            {
                GUI.Box(new Rect(0f, 0f, width, height), GUIContent.none);
                GUI.Label(new Rect(Padding, Padding, textWidth, textHeight), label, _label);
            }
            finally
            {
                GUI.matrix = previous;
            }
        }
    }
}

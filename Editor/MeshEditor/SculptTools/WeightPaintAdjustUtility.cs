using BaviGeometry.Common;
using System.Collections.Generic;
using BaviGeometry.MeshEditor.Core;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.MeshEditor.SculptTools
{
    static class WeightPaintAdjustUtility
    {
        public static void HandleBrushAdjust(SceneView sceneView, Event evt, SculptBrushSettings brush)
        {
            if (evt.type == EventType.MouseMove || evt.type == EventType.MouseDrag)
            {
                brush.UpdateAdjust(evt.mousePosition);
                evt.Use();
                sceneView.Repaint();
            }
            else if (evt.type == EventType.MouseDown && evt.button == 0)
            {
                brush.EndAdjust();
                evt.Use();
            }
            else if (evt.type == EventType.KeyDown)
            {
                if (evt.keyCode == KeyCode.Escape)
                    brush.CancelAdjust();
                else if (evt.keyCode == KeyCode.F || evt.keyCode == KeyCode.Return)
                    brush.EndAdjust();
                evt.Use();
            }
        }
    }
}

using UnityEngine;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// Where a world point lands in a Scene view's GUI coordinates (the ones Event.mousePosition
    /// uses): HandleUtility.WorldToGUIPoint's arithmetic, done with the camera's matrices once
    /// instead of several engine calls per point, so the whole picture can be projected for a
    /// pick. Pinned against Camera.WorldToScreenPoint by ElementPickingTests.
    /// </summary>
    public readonly struct ScreenProjection
    {
        readonly Matrix4x4 _viewProjection;
        readonly Rect _pixelRect;
        readonly float _pixelHeight;
        readonly float _pointsPerPixel;
        readonly Vector3 _cameraPosition;
        readonly Vector3 _cameraForward;
        readonly bool _orthographic;

        public ScreenProjection(Camera camera, float pixelsPerPoint)
        {
            _viewProjection = camera.projectionMatrix * camera.worldToCameraMatrix;
            _pixelRect = camera.pixelRect;
            _pixelHeight = camera.pixelHeight;
            _pointsPerPixel = pixelsPerPoint > 0 ? 1f / pixelsPerPoint : 1f;
            _cameraPosition = camera.transform.position;
            _cameraForward = camera.transform.forward;
            _orthographic = camera.orthographic;
        }

        public Vector3 CameraPosition => _cameraPosition;
        public Vector3 CameraForward => _cameraForward;
        public bool Orthographic => _orthographic;

        /// <summary>The GUI point of <paramref name="world"/>; false when it is behind the camera.</summary>
        public bool TryProject(Vector3 world, out Vector2 gui)
        {
            Vector4 clip = _viewProjection * new Vector4(world.x, world.y, world.z, 1f);
            if (_orthographic ? Vector3.Dot(world - _cameraPosition, _cameraForward) <= 0f : clip.w <= 1e-6f)
            {
                gui = default;
                return false;
            }
            float x = _pixelRect.x + (clip.x / clip.w * 0.5f + 0.5f) * _pixelRect.width;
            float y = _pixelRect.y + (clip.y / clip.w * 0.5f + 0.5f) * _pixelRect.height;
            gui = new Vector2(x, _pixelHeight - y) * _pointsPerPixel;
            return true;
        }

        /// <summary>The ray along which the camera sees <paramref name="world"/>: from the camera, or for an orthographic view from the camera's plane.</summary>
        public Ray RayTo(Vector3 world)
        {
            if (_orthographic)
            {
                float depth = Vector3.Dot(world - _cameraPosition, _cameraForward);
                return new Ray(world - _cameraForward * depth, _cameraForward);
            }
            return new Ray(_cameraPosition, (world - _cameraPosition).normalized);
        }
    }
}

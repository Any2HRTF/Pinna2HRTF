using HelixToolkit.SharpDX;
using HelixToolkit.WinUI.SharpDX;
using Microsoft.UI;
using System.Numerics;
namespace Pinna2HRTF.Windows;

internal static class EvenMeshLighting
{
    public static Action<bool> Install(Viewport3DX view)
    {
        view.Items.Add(new AmbientLight3D { Color = global::Windows.UI.Color.FromArgb(255, 60, 60, 60) });
        foreach (var direction in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ })
            view.Items.Add(new DirectionalLight3D { Direction = direction, Color = global::Windows.UI.Color.FromArgb(255, 30, 30, 30) });
        var key = new DirectionalLight3D { Color = global::Windows.UI.Color.FromArgb(255, 155, 155, 155) };
        view.Items.Add(key);
        var lightFromAnatomicalFront = false;
        void FollowCamera()
        {
            if (view.Camera is not PerspectiveCamera camera || camera.LookDirection.LengthSquared() < 1e-8f) return;
            var forward = Vector3.Normalize(camera.LookDirection);
            var across = Vector3.Cross(forward, Vector3.UnitZ);
            var right = across.LengthSquared() < 1e-8f ? Vector3.UnitX : Vector3.Normalize(across);
            var up = Vector3.Normalize(Vector3.Cross(right, forward));
            var projectedAnatomicalFront = Vector3.UnitX - forward * Vector3.Dot(Vector3.UnitX, forward);
            var sideLighting = lightFromAnatomicalFront ? -projectedAnatomicalFront : right;
            key.Direction = Vector3.Normalize(forward + sideLighting * .5f - up * .45f);
        }
        ProjectionCamera? observed = null; long directionToken = 0;
        void BindCamera()
        {
            observed?.UnregisterPropertyChangedCallback(ProjectionCamera.LookDirectionProperty, directionToken);
            observed = view.Camera as ProjectionCamera;
            if (observed != null) directionToken = observed.RegisterPropertyChangedCallback(ProjectionCamera.LookDirectionProperty, (_, _) => FollowCamera());
            FollowCamera();
        }
        view.RegisterPropertyChangedCallback(Viewport3DX.CameraProperty, (_, _) => BindCamera());
        view.Loaded += (_, _) => BindCamera();
        view.Unloaded += (_, _) => { observed?.UnregisterPropertyChangedCallback(ProjectionCamera.LookDirectionProperty, directionToken); observed = null; };
        BindCamera();
        return enableAnatomicalFront =>
        {
            lightFromAnatomicalFront = enableAnatomicalFront;
            FollowCamera();
        };
    }
}

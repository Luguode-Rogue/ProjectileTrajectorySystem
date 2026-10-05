extern alias TrajectoryNumerics;
using System;
using System.Collections.Generic;
using Vector2 = TrajectoryNumerics::System.Numerics.Vector2;
using TaleWorlds.Engine;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.GauntletUI;
using TaleWorlds.GauntletUI.BaseTypes;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.View.MissionViews;
using TaleWorlds.MountAndBlade.View.Screens;
using TaleWorlds.TwoDimension;
using TaleWorlds.ScreenSystem;

namespace ProjectileTrajectorySystem
{
    // 世界线段只暂存一帧，在 UI 渲染阶段用最终相机投影；不创建逐点实体或逐线 Widget。
    internal static class ScreenTrajectoryRenderer
    {
        internal struct Segment
        {
            public Vec3 Start, End;
            public uint Color;
            public int PathId;
        }

        internal static readonly List<Segment> Segments = new List<Segment>(1024);
        private static int _pathId;
        public static void BeginFrame()
        {
            Segments.Clear();
            _pathId = 0;
        }
        public static void BeginTrajectory() => _pathId++;
        public static void Add(Vec3 start, Vec3 end, uint color)
        {
            if (ProjectileTrajectorySettingsManager.Settings.UseScreenProjectionDisplay)
                Segments.Add(new Segment { Start = start, End = end, Color = color, PathId = _pathId });
        }
    }

    public sealed class ScreenTrajectoryMissionView : MissionView
    {
        private GauntletLayer _layer;

        public override void OnMissionScreenInitialize()
        {
            base.OnMissionScreenInitialize();
            if (_layer != null) return;

            // SubModule.OnMissionBehaviorInitialize 晚于屏幕批量 RegisterView。
            // AddMissionBehavior 只加入任务列表，不会给视图设置 MissionScreen。
            // 使用本任务的屏幕处理器补注册，不重复 AddMissionView/添加行为。
            if (MissionScreen == null)
            {
                var state = MissionState.Current;
                var screen = state?.Handler as MissionScreen;
                if (state?.CurrentMission != Mission || screen == null || screen.Mission != Mission)
                    return; // 无图形屏幕的任务不创建 UI。
                screen.RegisterView(this);
            }

            _layer = new GauntletLayer("ProjectileTrajectoryProjection", 1, false);
            new TrajectoryWidget(_layer.UIContext, this) { ParentWidget = _layer.UIContext.Root };
            MissionScreen.AddLayer(_layer);
        }

        public override void OnMissionScreenFinalize()
        {
            ScreenTrajectoryRenderer.BeginFrame();
            if (_layer != null && MissionScreen != null) MissionScreen.RemoveLayer(_layer);
            _layer = null;
            base.OnMissionScreenFinalize();
        }

        private sealed class TrajectoryWidget : Widget
        {
            private readonly ScreenTrajectoryMissionView _view;
            public TrajectoryWidget(UIContext context, ScreenTrajectoryMissionView view) : base(context)
            {
                _view = view;
                WidthSizePolicy = SizePolicy.StretchToParent;
                HeightSizePolicy = SizePolicy.StretchToParent;
                DoNotAcceptEvents = true;
            }

            protected override void OnRender(TwoDimensionContext context, TwoDimensionDrawContext drawContext)
            {
                var settings = ProjectileTrajectorySettingsManager.Settings;
                var mission = _view.Mission;
                var screen = _view.MissionScreen;
                if (!settings.EnableTrajectory || !settings.UseScreenProjectionDisplay
                    || mission == null || mission.MissionIsEnding || !mission.IsDeploymentFinished
                    || screen == null || screen.IsPhotoModeEnabled || !screen.IsActive) return;

                Camera camera = screen.CustomCamera ?? screen.CombatCamera;
                var sprite = Context.SpriteData.GetSprite("BlankWhiteSquare_9");
                if (camera == null || sprite?.Texture == null) return;

                // WorldToScreenInsideUsableArea 返回显示像素，直接绘制像素坐标，
                // 不再乘 UI Scale，也不使用 DLSS 内部渲染分辨率。
                // 使用与投影 API 一致的显示像素范围，避免依赖 Widget.Size 的版本签名。
                float width = TaleWorlds.Engine.Screen.RealScreenResolutionWidth * ScreenManager.UsableArea.X;
                float height = TaleWorlds.Engine.Screen.RealScreenResolutionHeight * ScreenManager.UsableArea.Y;
                if (width <= 0f || height <= 0f) return;
                int pathId = -1;
                bool stopped = false, enteredScreen = false;
                bool previousEndVisible = false;
                Vec3 previousEnd = Vec3.Invalid;
                foreach (var segment in ScreenTrajectoryRenderer.Segments)
                {
                    if (pathId != segment.PathId)
                    {
                        pathId = segment.PathId;
                        stopped = enteredScreen = previousEndVisible = false;
                        previousEnd = Vec3.Invalid;
                    }
                    if (stopped) continue;
                    Vec3 start = segment.Start, end = segment.End;
                    if (!Project(camera, start, out Vector2 a, out float wa)
                        || !Project(camera, end, out Vector2 b, out float wb))
                    {
                        if (enteredScreen) stopped = true;
                        continue;
                    }
                    if (wa <= 0.001f && wb <= 0.001f)
                    {
                        if (enteredScreen) stopped = true;
                        continue;
                    }
                    // 相机平面裁剪：避免背后端点翻转后横穿整个画面。
                    if (wa <= 0.001f || wb <= 0.001f)
                    {
                        float t = (0.0011f - wa) / (wb - wa);
                        Vec3 clipped = start + (end - start) * t;
                        if (!Project(camera, clipped, out Vector2 p, out float w) || w <= 0f) continue;
                        if (wa <= 0.001f) a = p; else b = p;
                    }
                    if (!Clip(ref a, ref b, width, height))
                    {
                        if (enteredScreen) stopped = true;
                        continue;
                    }
                    enteredScreen = true;
                    // 相邻线段共用端点，每个可视采样点通常只做一次射线检测。
                    bool startVisible = previousEnd == start && previousEndVisible
                        || IsVisible(mission.Scene, camera.Position, start);
                    if (!startVisible) { stopped = true; continue; }
                    bool endVisible = IsVisible(mission.Scene, camera.Position, end);
                    // 中点也检查，避免两个端点都可见时整段跨过遮挡区域。
                    Vec3 hiddenEnd = end;
                    Vec3 sampleMiddle = (start + end) * 0.5f;
                    if (!IsVisible(mission.Scene, camera.Position, sampleMiddle))
                    {
                        endVisible = false;
                        hiddenEnd = sampleMiddle;
                    }
                    previousEnd = end;
                    previousEndVisible = endVisible;
                    if (!endVisible)
                    {
                        // 收敛到首次遮挡边界，保留最后一小段可视部分。
                        Vec3 visible = start, hidden = hiddenEnd;
                        for (int i = 0; i < 5; i++)
                        {
                            Vec3 middle = (visible + hidden) * 0.5f;
                            if (IsVisible(mission.Scene, camera.Position, middle)) visible = middle;
                            else hidden = middle;
                        }
                        stopped = true;
                        if (!Project(camera, visible, out b, out float visibleW) || visibleW <= 0f) continue;
                        if (!Project(camera, start, out a, out _) || !Clip(ref a, ref b, width, height)) continue;
                    }
                    else if (wb <= 0.001f || b.X <= 0f || b.X >= width || b.Y <= 0f || b.Y >= height)
                        stopped = true;
                    Vector2 delta = b - a;
                    float length = delta.Length();
                    if (length < 0.5f) continue;
                    var rectangle = Rectangle2D.Create();
                    rectangle.LocalPosition = a + new Vector2(delta.Y, -delta.X) / length;
                    rectangle.LocalPivot = Vector2.Zero;
                    rectangle.LocalScale = new Vector2(length, 2f);
                    rectangle.LocalRotation = (float)(Math.Atan2(delta.Y, delta.X) * 180.0 / Math.PI);
                    rectangle.CalculateMatrixFrame(Rectangle2D.Invalid);
                    var material = drawContext.CreateSimpleMaterial();
                    material.Color = Color.FromUint(segment.Color);
                    material.ColorFactor = 1f;
                    material.AlphaFactor = Context.ContextAlpha;
                    material.SaturationFactor = 1f;
                    material.ValueFactor = 1f;
                    material.Scale = 1f;
                    material.OverlayEnabled = false;
                    material.CircularMaskingEnabled = false;
                    material.NinePatchParameters = default;
                    drawContext.DrawSprite(sprite, material, rectangle, 1f);
                }
            }

            private static bool IsVisible(Scene scene, Vec3 cameraPosition, Vec3 point)
            {
                float distance = (point - cameraPosition).Length;
                if (distance <= 0.05f) return true;
                return !scene.RayCastForClosestEntityOrTerrain(cameraPosition, point,
                    out float hitDistance, out _, out _, 0.01f)
                    || hitDistance >= distance - 0.05f;
            }

            private static bool Project(Camera camera, Vec3 position, out Vector2 point, out float w)
            {
                float x = 0f, y = 0f;
                w = 0f;
                MBWindowManager.WorldToScreenInsideUsableArea(camera, position, ref x, ref y, ref w);
                point = new Vector2(x, y);
                return Finite(x) && Finite(y) && Finite(w);
            }

            private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

            // Liang-Barsky 裁剪，保留穿过屏幕但两端都在屏幕外的线段。
            private static bool Clip(ref Vector2 a, ref Vector2 b, float width, float height)
            {
                Vector2 delta = b - a;
                float low = 0f, high = 1f;
                if (!Boundary(-delta.X, a.X, ref low, ref high)
                    || !Boundary(delta.X, width - a.X, ref low, ref high)
                    || !Boundary(-delta.Y, a.Y, ref low, ref high)
                    || !Boundary(delta.Y, height - a.Y, ref low, ref high)) return false;
                b = a + delta * high;
                a += delta * low;
                return true;
            }

            private static bool Boundary(float p, float q, ref float low, ref float high)
            {
                if (Math.Abs(p) < 0.00001f) return q >= 0f;
                float ratio = q / p;
                if (p < 0f) { if (ratio > high) return false; low = Math.Max(low, ratio); }
                else { if (ratio < low) return false; high = Math.Min(high, ratio); }
                return true;
            }
        }
    }
}

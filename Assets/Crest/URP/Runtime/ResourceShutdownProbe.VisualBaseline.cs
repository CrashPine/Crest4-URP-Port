// MIT. P14 comparison recorder for the existing ocean and river scenes.
#if CREST_RESOURCE_PROBE
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace Crest.URP.Diagnostics
{
    public sealed partial class ResourceShutdownProbe
    {
        [Serializable]
        sealed class VisualBaselineReport
        {
            public string unity, api, gpu, scene, pipeline, quality, antialiasing, failure;
            public string mode;
            public Vector3 sunDirection;
            public float sunIntensity, ambientIntensity, reflectionIntensity, windKph, windHeading, renderScale;
            public float roughness, directionalLightBoost;
            public float whitecapCoverage, whitecapStrength, foamFadeRate;
            public bool postProcessing, frameTimingEnabled;
            public bool normalMapping;
            public float normalMapScale, normalMapStrength;
            public int width, height, lodCount, lodResolution, fps, captures, gpuSamples, focusedFrames, frames, errors;
            public int temporalFrames, stpFrames, internalWidth, internalHeight, motionSamples;
            public double seconds, cpuMedianMs, cpuP95Ms, gpuMedianMs, gpuP95Ms;
        }

        VisualBaselineReport _visualBaseline;
        const int BaselineFps = 12;
        const int BaselineSimulationFps = 60;

        sealed class BaselineClock : ITimeProvider
        {
            readonly int _startFrame = Time.frameCount;
            public float CurrentTime => (Time.frameCount - _startFrame) * DeltaTime;
            public float DeltaTime => 1f / BaselineSimulationFps;
            public float DeltaTimeDynamics => DeltaTime;
        }

        IEnumerator VisualBaseline(string scene)
        {
            bool river = scene == "river";
            bool timing = Array.IndexOf(Environment.GetCommandLineArgs(), "-crestBaselineTiming") >= 0;
            string temporal = Argument("-crestBaselineTemporal", "");
            bool motion = Array.IndexOf(Environment.GetCommandLineArgs(), "-crestBaselineMotion") >= 0;
            _visualBaseline = new VisualBaselineReport
            {
                unity = Application.unityVersion,
                api = SystemInfo.graphicsDeviceType.ToString(),
                gpu = SystemInfo.graphicsDeviceName,
                mode = timing ? "ordinary-frame timing" : "fixed-time capture",
                frameTimingEnabled = FrameTimingManager.IsFeatureEnabled(),
            };
            CheckExample(river || scene == "ocean", "Visual baseline must select ocean or river.");
            CheckExample(temporal.Length == 0 || (!river && !timing && temporal is "none" or "taa" or "spatial" or "stp"),
                "Temporal comparison requires ocean and mode none, taa, spatial or stp.");
            CheckExample(!motion || temporal is "taa" or "stp", "Motion readback requires TAA or STP.");
            CheckExample(!timing || (!Application.isBatchMode && _visualBaseline.frameTimingEnabled),
                "Timing requires a visible Player with Frame Timing Stats.");
            Time.captureFramerate = timing ? 0 : BaselineSimulationFps;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            yield return SceneManager.LoadSceneAsync(river ? 2 : 1);

            var camera = Camera.main;
            var ocean = OceanRenderer.Instance;
            CheckExample(camera != null && ocean != null, "Missing baseline ocean or camera.");
            ocean.ViewCamera = camera;
            var route = camera.GetComponent<LargeWaveCameraRoute>();
            CheckExample(river || route != null, "Missing large-waves camera route.");
            if (river)
                camera.transform.SetPositionAndRotation(new Vector3(26f, -20.97f, 300.67f), Quaternion.Euler(90f, 0f, 0f));

            var material = ocean.OceanMaterial;
            CheckExample(material != null, "Missing baseline ocean material.");
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-crestBaselineP13Reflections") >= 0)
            {
                CheckExample(!river && !timing, "P13 reflections are only available for ocean captures.");
                // This is a standalone Player, so changes remain in this process.
                material.SetFloat("_Roughness", 0f);
                material.SetFloat("_DirectionalLightBoost", 7f);
            }
            _visualBaseline.roughness = material.GetFloat("_Roughness");
            _visualBaseline.directionalLightBoost = material.GetFloat("_DirectionalLightBoost");
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-crestBaselineNoRipples") >= 0)
            {
                CheckExample(!river && !timing, "Normal-map control is only available for ocean captures.");
                material.DisableKeyword("_APPLYNORMALMAPPING_ON");
                material.SetFloat("_ApplyNormalMapping", 0f);
            }
            _visualBaseline.normalMapping = material.IsKeywordEnabled("_APPLYNORMALMAPPING_ON");
            _visualBaseline.normalMapScale = material.GetFloat("_NormalsScale");
            _visualBaseline.normalMapStrength = material.GetFloat("_NormalsStrength");
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-crestBaselineDefaultFoam") >= 0)
            {
                CheckExample(!river && !timing, "Default foam control is only available for ocean captures.");
                ocean._simSettingsFoam = null;
            }
            var foam = ocean._lodDataFoam?.Settings;
            if (foam != null)
            {
                _visualBaseline.whitecapCoverage = foam._waveFoamCoverage;
                _visualBaseline.whitecapStrength = foam._waveFoamStrength;
                _visualBaseline.foamFadeRate = foam._foamFadeRate;
            }

            var pipeline = (UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline;
            var cameraData = camera.GetUniversalAdditionalCameraData();
            if (temporal.Length > 0)
            {
                bool stp = temporal == "stp";
                _visualBaseline.mode = "temporal comparison " + temporal;
                pipeline.renderScale = stp || temporal == "spatial" ? .67f : 1f;
                pipeline.upscalingFilter = stp ? UpscalingFilterSelection.STP : UpscalingFilterSelection.Linear;
                pipeline.msaaSampleCount = 1;
                camera.allowMSAA = false;
                camera.allowDynamicResolution = false;
                // Keep post-processing identical while changing the temporal reconstruction mode.
                cameraData.renderPostProcessing = true;
                cameraData.antialiasing = temporal == "taa" || stp ? AntialiasingMode.TemporalAntiAliasing : AntialiasingMode.None;
            }
            var sun = RenderSettings.sun;
            string sunElevation = Argument("-crestBaselineSunElevation", "");
            string sunYaw = Argument("-crestBaselineSunYaw", "");
            if (sunElevation.Length > 0 || sunYaw.Length > 0)
            {
                CheckExample(sun != null && sun.type == LightType.Directional, "Sun angle controls require a directional scene sun.");
                var rotation = sun.transform.eulerAngles;
                if (sunElevation.Length > 0)
                    CheckExample(float.TryParse(sunElevation, NumberStyles.Float, CultureInfo.InvariantCulture, out rotation.x)
                        && rotation.x > 0f && rotation.x <= 90f, "Sun elevation must be greater than 0 and at most 90 degrees.");
                if (sunYaw.Length > 0)
                    CheckExample(float.TryParse(sunYaw, NumberStyles.Float, CultureInfo.InvariantCulture, out rotation.y)
                        && rotation.y >= 0f && rotation.y < 360f, "Sun yaw must be in [0, 360) degrees.");
                sun.transform.rotation = Quaternion.Euler(rotation);
            }
            _visualBaseline.scene = SceneManager.GetActiveScene().path;
            _visualBaseline.pipeline = pipeline.name;
            _visualBaseline.quality = QualitySettings.names[QualitySettings.GetQualityLevel()];
            _visualBaseline.antialiasing = cameraData.antialiasing.ToString();
            _visualBaseline.postProcessing = cameraData.renderPostProcessing;
            _visualBaseline.sunDirection = sun != null ? sun.transform.forward : Vector3.zero;
            _visualBaseline.sunIntensity = sun != null ? sun.intensity : 0f;
            _visualBaseline.ambientIntensity = RenderSettings.ambientIntensity;
            _visualBaseline.reflectionIntensity = RenderSettings.reflectionIntensity;
            _visualBaseline.windKph = ocean.WindSpeedKPH;
            _visualBaseline.windHeading = ocean.WindDirectionAngle;
            _visualBaseline.renderScale = pipeline.renderScale;
            _visualBaseline.lodCount = ocean.CurrentLodCount;
            _visualBaseline.lodResolution = ocean.LodDataResolution;

            if (temporal.Length > 0) yield return RecordTemporalRoute(camera, route, ocean, temporal, motion);
            else if (timing) yield return MeasureBaselineTiming(camera, route);
            else yield return RecordBaselineRoute(camera, route, ocean);
            CheckExample(_errors == 0, "Baseline Player reported errors.");
            WriteVisualBaseline();
            Application.Quit(0);
        }

        sealed class TemporalCameraObserver : ICameraGraphPass
        {
            static readonly MethodInfo IsTaa = typeof(UniversalCameraData).GetMethod("IsTemporalAAEnabled", BindingFlags.Instance | BindingFlags.NonPublic);
            static readonly MethodInfo IsStp = typeof(UniversalCameraData).GetMethod("IsSTPEnabled", BindingFlags.Instance | BindingFlags.NonPublic);
            static readonly PropertyInfo RendererPostProcessing = typeof(UniversalRenderer).GetProperty("postProcessEnabled", BindingFlags.Instance | BindingFlags.NonPublic);
            static readonly PropertyInfo MotionHistory = typeof(UniversalAdditionalCameraData).GetProperty("motionVectorsPersistentData", BindingFlags.Instance | BindingFlags.NonPublic);
            static readonly PropertyInfo CurrentViewProjection = MotionHistory.PropertyType.GetProperty("viewProjection", BindingFlags.Instance | BindingFlags.NonPublic);
            static readonly PropertyInfo PreviousViewProjection = MotionHistory.PropertyType.GetProperty("previousViewProjection", BindingFlags.Instance | BindingFlags.NonPublic);
            public Camera Camera;
            public int Frames, TaaFrames, StpFrames, Width, Height;
            public int SampleStep = -1;
            public string ReadFailure;
            public int PositivePanSamples;
            public readonly SortedDictionary<int, string> Motion = new SortedDictionary<int, string>();
            public RenderPassEvent Stage => RenderPassEvent.BeforeRenderingPostProcessing;

            RTHandle _readbackTarget;
            float _matrixDelta;

            sealed class MotionPass
            {
                public TextureHandle Source, Destination;
            }

            public void Record(RenderGraph graph, ContextContainer frameData)
            {
                var data = frameData.Get<UniversalCameraData>();
                if (data.camera != Camera) return;
                Frames++;
                bool postProcessing = data.postProcessEnabled && (bool)RendererPostProcessing.GetValue(data.renderer);
                if (postProcessing && (bool)IsTaa.Invoke(data, null)) TaaFrames++;
                if (postProcessing && (bool)IsStp.Invoke(data, null)) StpFrames++;
                Width = data.cameraTargetDescriptor.width;
                Height = data.cameraTargetDescriptor.height;
                if (SampleStep < 0) return;
                var history = MotionHistory.GetValue(Camera.GetUniversalAdditionalCameraData());
                var current = (Matrix4x4)CurrentViewProjection.GetValue(history);
                var previous = (Matrix4x4)PreviousViewProjection.GetValue(history);
                _matrixDelta = 0;
                for (int i = 0; i < 16; i++) _matrixDelta = Mathf.Max(_matrixDelta, Mathf.Abs(current[i] - previous[i]));
                var texture = frameData.Get<UniversalResourceData>().motionVectorColor;
                if (!texture.IsValid())
                {
                    ReadFailure = "URP did not publish its motion texture.";
                    return;
                }
                var desc = graph.GetTextureDesc(texture);
                if (_readbackTarget == null)
                    _readbackTarget = RTHandles.Alloc(Width, Height, colorFormat: desc.format, name: "Crest motion readback");
                var destination = graph.ImportTexture(_readbackTarget);
                using var pass = graph.AddUnsafePass<MotionPass>("Crest diagnostic motion readback", out var payload);
                payload.Source = texture;
                payload.Destination = destination;
                pass.UseTexture(texture, AccessFlags.Read);
                pass.UseTexture(destination, AccessFlags.WriteAll);
                pass.SetRenderFunc((MotionPass input, UnsafeGraphContext context) =>
                {
                    Texture source = input.Source;
                    Texture target = input.Destination;
                    context.cmd.CopyTexture(source, target);
                });
            }

            public void Release() => _readbackTarget?.Release();

            public void ReadMotion(int step)
            {
                if (_readbackTarget == null || ReadFailure != null) return;
                var request = AsyncGPUReadback.Request(_readbackTarget.rt);
                request.WaitForCompletion();
                if (request.hasError)
                {
                    ReadFailure = $"Motion texture readback failed at step {step}.";
                    return;
                }
                int width = request.width, height = request.height;
                var image = request.GetData<ushort>();
                if (image.Length != width * height * 2)
                {
                    ReadFailure = $"Unexpected motion texture layout at step {step}.";
                    return;
                }
                double sum = 0;
                float peak = 0, fullPeak = 0;
                int count = 0, active = 0;
                for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int index = (y * width + x) * 2;
                    float pixels = new Vector2(Mathf.HalfToFloat(image[index]) * width, Mathf.HalfToFloat(image[index + 1]) * height).magnitude;
                    if (!float.IsFinite(pixels))
                    {
                        ReadFailure = $"Non-finite motion vector at step {step}.";
                        return;
                    }
                    fullPeak = Mathf.Max(fullPeak, pixels);
                    if (y < height * .44f || y >= height * .65f || x < width * .78f || x >= width * .94f) continue;
                    sum += pixels;
                    peak = Mathf.Max(peak, pixels);
                    if (pixels > .05f) active++;
                    count++;
                }
                if (step >= 120 && step < 240 && active > count / 2) PositivePanSamples++;
                bool nativePassRan = (Camera.depthTextureMode & DepthTextureMode.MotionVectors) != 0;
                Motion.Add(step, FormattableString.Invariant($"{step},{width},{height},{count},{active},{sum / count:R},{peak:R},{fullPeak:R},{_matrixDelta:R},{nativePassRan}"));
            }
        }

        static readonly int[] MotionSteps = { 32, 64, 96, 148, 176, 216, 308, 356, 404 };

        IEnumerator RecordTemporalRoute(Camera camera, LargeWaveCameraRoute route, OceanRenderer ocean, string mode, bool motion)
        {
            const int warmup = 60, frames = 480, stride = 4;
            const int width = 640, height = 360;
            var directory = Argument("-crestProbeImages", ".");
            Directory.CreateDirectory(directory);
            _visualBaseline.width = width;
            _visualBaseline.height = height;
            _visualBaseline.fps = BaselineSimulationFps / stride;
            bool originalEnabled = camera.enabled;
            camera.enabled = false;
            camera.aspect = (float)width / height;
            route.enabled = false;
            _examplesTarget = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            CheckExample(_examplesTarget.Create(), "Temporal comparison target creation failed.");
            var originalTarget = camera.targetTexture;
            camera.targetTexture = _examplesTarget;
            var observer = new TemporalCameraObserver { Camera = camera };
            CameraGraphPassRegistry.Register(observer);
            var clock = new BaselineClock();
            ocean.PushTimeProvider(clock);
            var rows = new StringBuilder("image,step,frame,ocean_time,section,camera_x,camera_y,camera_z,yaw,relative_height,lod_scale,taa,stp,render_width,render_height\n");
            var entry = new Vector3(0, 4, -20);
            var dipped = new Vector3(0, -5, -15);
            var overview = new Vector3(10, 52, -45);
            int first = Time.frameCount;
            try
            {
                for (int i = -warmup; i < frames; i++)
                {
                    int step = i;
                    int expectedFrame = first + i + warmup;
                    string section = i < 120 ? "fixed" : i < 240 ? "pan" : "crossing_lod";
                    float travel = Mathf.Clamp01((i - 240) / 239f);
                    var position = travel < .5f
                        ? Vector3.Lerp(entry, dipped, Mathf.SmoothStep(0, 1, travel * 2))
                        : Vector3.Lerp(dipped, overview, Mathf.SmoothStep(0, 1, travel * 2 - 1));
                    float yaw = i < 120 ? 0 : i < 240
                        ? 27f * Mathf.Sin(Mathf.PI * (i - 120) / 120f) : 0;
                    camera.transform.SetPositionAndRotation(position,
                        Quaternion.AngleAxis(yaw, Vector3.up) * Quaternion.LookRotation(new Vector3(1, 0, 0) - position));
                    int before = observer.Frames;
                    int taa = observer.TaaFrames, stp = observer.StpFrames;
                    observer.SampleStep = motion && Array.IndexOf(MotionSteps, step) >= 0 ? step : -1;
                    string image = step >= 0 && step % stride == 0 ? $"frame-{step / stride:D4}.png" : "";
                    string next = motion && Array.IndexOf(MotionSteps, step - 1) >= 0 ? $"motion-next-{step - 1:D4}.png" : "";
                    yield return SceneCapture(() =>
                    {
                        CheckExample(Time.frameCount == expectedFrame, "Temporal capture must render every simulation frame.");
                        if (image.Length > 0 || next.Length > 0) ReadExample(camera, image.Length > 0 ? image : next);
                        else
                        {
                            RenderPipeline.SubmitRenderRequest(camera, new UniversalRenderPipeline.SingleCameraRequest { destination = _examplesTarget });
                        }
                    });
                    CheckExample(observer.Frames == before + 1, "Temporal comparison did not observe a single URP graph.");
                    CheckExample(_errors == 0, "Temporal render graph reported an error. See the Player log.");
                    if (observer.SampleStep >= 0) observer.ReadMotion(step);
                    if (image.Length > 0) _visualBaseline.captures++;
                    if (step < 0) continue;
                    int usedTaa = observer.TaaFrames - taa, usedStp = observer.StpFrames - stp;
                    CheckExample(usedTaa == (mode is "taa" or "stp" ? 1 : 0) && usedStp == (mode == "stp" ? 1 : 0),
                        $"Reconstruction mode did not activate: {mode}, TAA={usedTaa}, STP={usedStp}.");
                    rows.AppendLine(FormattableString.Invariant(
                        $"{image},{step},{expectedFrame},{ocean.CurrentTime:R},{section},{position.x:R},{position.y:R},{position.z:R},{yaw:R},{ocean.ViewerHeightAboveWater:R},{ocean.Scale:R},{usedTaa},{usedStp},{observer.Width},{observer.Height}"));
                }
                File.WriteAllText(Path.Combine(directory, "frames.csv"), rows.ToString());
                _visualBaseline.frames = observer.Frames;
                _visualBaseline.temporalFrames = observer.TaaFrames;
                _visualBaseline.stpFrames = observer.StpFrames;
                _visualBaseline.internalWidth = observer.Width;
                _visualBaseline.internalHeight = observer.Height;
                _visualBaseline.seconds = (double)frames / BaselineSimulationFps;
                if (motion)
                {
                    CheckExample(observer.ReadFailure == null, observer.ReadFailure);
                    CheckExample(observer.Motion.Count == MotionSteps.Length, "Incomplete URP motion readbacks.");
                    File.WriteAllText(Path.Combine(directory, "motion.csv"),
                        "step,width,height,samples,above_0_05px,mean_magnitude_px,max_magnitude_px,full_frame_max_px,matrix_delta,native_pass_ran\n"
                        + string.Join("\n", observer.Motion.Values) + "\n");
                    _visualBaseline.motionSamples = observer.Motion.Count;
                    CheckExample(observer.PositivePanSamples >= 2, "The camera pan did not produce usable motion vectors.");
                }
            }
            finally
            {
                ocean.PopTimeProvider(clock);
                CameraGraphPassRegistry.Unregister(observer);
                observer.Release();
                camera.targetTexture = originalTarget;
                camera.enabled = originalEnabled;
                ReleaseVisualBaselineTarget();
            }
        }

        IEnumerator RecordBaselineRoute(Camera camera, LargeWaveCameraRoute route, OceanRenderer ocean)
        {
            var directory = Argument("-crestProbeImages", ".");
            Directory.CreateDirectory(directory);
            _visualBaseline.width = 640;
            _visualBaseline.height = 360;
            _visualBaseline.fps = BaselineFps;
            camera.aspect = 16f / 9f;
            _examplesTarget = new RenderTexture(640, 360, 24, RenderTextureFormat.ARGB32);
            CheckExample(_examplesTarget.Create(), "Baseline target creation failed.");
            var clock = new BaselineClock();
            ocean.PushTimeProvider(clock);
            for (int i = 0; i < 60; i++) yield return null;
            RestartBaselineRoute(route);
            yield return null;
            float duration = route == null ? 6f : (float)SceneGet(route, "_secondsPerLeg") * ((Vector3[])SceneGet(route, "_positions")).Length;
            int count = Mathf.RoundToInt(duration * BaselineFps);
            int firstFrame = Time.frameCount;
            var frames = new StringBuilder("image,frame,ocean_time,camera_x,camera_y,camera_z,rotation_x,rotation_y,rotation_z,rotation_w,fov,relative_height,lod_scale\n");
            for (int i = 0; i < count; i++)
            {
                int frame = firstFrame + i * (BaselineSimulationFps / BaselineFps);
                while (Time.frameCount < frame) yield return null;
                string image = $"frame-{i:D4}.png";
                yield return SceneCapture(() =>
                {
                    CheckExample(Time.frameCount == frame, "Baseline capture cadence changed.");
                    ReadExample(camera, image);
                    var p = camera.transform.position;
                    var q = camera.transform.rotation;
                    frames.AppendLine(FormattableString.Invariant(
                        $"{image},{frame},{ocean.CurrentTime:R},{p.x:R},{p.y:R},{p.z:R},{q.x:R},{q.y:R},{q.z:R},{q.w:R},{camera.fieldOfView:R},{ocean.ViewerHeightAboveWater:R},{ocean.Scale:R}"));
                    _visualBaseline.captures++;
                });
            }

            File.WriteAllText(Path.Combine(directory, "frames.csv"), frames.ToString());
            _visualBaseline.seconds = duration;
            ocean.PopTimeProvider(clock);
            ReleaseVisualBaselineTarget();
        }

        IEnumerator MeasureBaselineTiming(Camera camera, LargeWaveCameraRoute route)
        {
            string seconds = Argument("-crestBaselineSeconds", "60");
            CheckExample(int.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out int duration) && duration >= 1 && duration <= 600,
                "Timing duration must be 1–600 seconds.");
            CheckExample(camera.enabled, "Timing requires the actual main camera.");
            _visualBaseline.width = Screen.width;
            _visualBaseline.height = Screen.height;
            var warmUntil = Time.realtimeSinceStartupAsDouble + 10;
            while (Time.realtimeSinceStartupAsDouble < warmUntil)
            {
                FrameTimingManager.CaptureFrameTimings();
                yield return null;
            }

            RestartBaselineRoute(route);
            var timings = new FrameTiming[1];
            var cpu = new List<double>();
            var gpu = new List<double>();
            var rows = new StringBuilder("frame_start,cpu_ms,gpu_ms\n");
            ulong previous = 0;
            var started = Time.realtimeSinceStartupAsDouble;
            while (Time.realtimeSinceStartupAsDouble - started < duration)
            {
                _visualBaseline.frames++;
                if (Application.isFocused) _visualBaseline.focusedFrames++;
                FrameTimingManager.CaptureFrameTimings();
                yield return null;
                if (FrameTimingManager.GetLatestTimings(1, timings) == 0 || timings[0].frameStartTimestamp == previous) continue;
                var frame = timings[0];
                previous = frame.frameStartTimestamp;
                if (frame.cpuFrameTime > 0 && double.IsFinite(frame.cpuFrameTime)) cpu.Add(frame.cpuFrameTime);
                if (frame.gpuFrameTime > 0 && double.IsFinite(frame.gpuFrameTime)) gpu.Add(frame.gpuFrameTime);
                rows.AppendLine(FormattableString.Invariant($"{previous},{frame.cpuFrameTime:R},{frame.gpuFrameTime:R}"));
            }

            string directory = Argument("-crestProbeImages", ".");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "timings.csv"), rows.ToString());
            _visualBaseline.seconds = Time.realtimeSinceStartupAsDouble - started;
            _visualBaseline.gpuSamples = gpu.Count;
            (_visualBaseline.cpuMedianMs, _visualBaseline.cpuP95Ms) = BaselinePercentiles(cpu);
            (_visualBaseline.gpuMedianMs, _visualBaseline.gpuP95Ms) = BaselinePercentiles(gpu);
            CheckExample(gpu.Count > 0, "GPU timings are unavailable on this run.");
        }

        static (double median, double p95) BaselinePercentiles(List<double> values)
        {
            if (values.Count == 0) return (0, 0);
            values.Sort();
            int middle = values.Count / 2;
            double median = values.Count % 2 == 0 ? (values[middle - 1] + values[middle]) * .5 : values[middle];
            return (median, values[(int)Math.Ceiling(values.Count * .95) - 1]);
        }

        static void RestartBaselineRoute(LargeWaveCameraRoute route)
        {
            if (route == null) return;
            route.enabled = false;
            route.enabled = true;
        }

        void ReleaseVisualBaselineTarget()
        {
            if (_examplesTarget == null) return;
            _examplesTarget.Release();
            Destroy(_examplesTarget);
            _examplesTarget = null;
        }

        void WriteVisualBaseline()
        {
            _visualBaseline.errors = _errors;
            File.WriteAllText(Argument("-crestProbeOutput", "VisualBaseline.json"), JsonUtility.ToJson(_visualBaseline, true));
        }

        void SaveVisualBaselineFailure(Exception error)
        {
            ReleaseVisualBaselineTarget();
            _visualBaseline.failure = error.ToString();
            WriteVisualBaseline();
        }
    }
}
#endif

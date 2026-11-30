// Crest 4 URP port. MIT; see LICENSE.Crest.
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.IO;
using System;
using Object = UnityEngine.Object;
using Crest;
using Crest.URP;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

public class StormWindTests
{
    [UnityTest, Timeout(240000)]
    public IEnumerator LargeWavesWeatherRunsWithLiveBoatFoamAndWake()
    {
        bool previousGraphics = OceanRenderer.EnableGraphicsInBatchMode;
        int previousCaptureRate = Time.captureFramerate;
        OceanRenderer.EnableGraphicsInBatchMode = true;
        EditorSceneManager.OpenScene("Assets/CrestPortDemos/Ocean_LargeWaves.unity");
        yield return new EnterPlayMode();

        var ocean = OceanRenderer.Instance;
        var demo = Object.FindAnyObjectByType<LargeWavesWeatherDemo>();
        var camera = Camera.main;
        var boat = Object.FindAnyObjectByType<BoatProbes>();
        var original = Object.FindAnyObjectByType<ShapeFFT>();
        var foam = ocean._lodDataFoam;
        var wake = ocean._lodDataDynWaves;
        var clock = ocean.gameObject.AddComponent<TimeProviderCustom>();
        var fence = new GameObject("Boat query pacing").AddComponent<BoatProbesQueryFence>();
        const float delta = 1f / 60f;
        clock._overrideTime = clock._overrideDeltaTime = clock._paused = true;
        clock._deltaTime = delta;
        ocean.PushTimeProvider(clock);
        try
        {
            Time.captureFramerate = 60;
            Assert.That(demo, Is.Not.Null);
            Assert.That(boat, Is.Not.Null);
            Assert.That(foam, Is.Not.Null);
            Assert.That(wake, Is.Not.Null);
            Assert.That(demo.DynamicWeather, Is.False);
            Assert.That(original.isActiveAndEnabled, Is.True);
            camera.GetComponent<LargeWaveCameraRoute>().enabled = false;
            camera.transform.position = new Vector3(0f, 7f, 0f);
            demo.SetDynamicWeather(true);
            Assert.That(demo.DynamicWeather, Is.True);
            Assert.That(original.enabled, Is.False);

            var controller = demo.Weather;
            var sources = controller.GetComponentsInChildren<ShapeFFT>();
            Assert.That(sources.Length, Is.EqualTo(4));
            var swell = sources.Single(source => source.name == "Long Swell");
            float swellHeading = swell.WaveDirectionHeadingAngle;
            var commands = new Dictionary<int, StormTransition.Weather>
            {
                [300] = StormTransition.Weather.Storm,
                [1050] = StormTransition.Weather.TurnedStorm,
                [1200] = StormTransition.Weather.Storm,
                [1260] = StormTransition.Weather.TurnedStorm,
                [2040] = StormTransition.Weather.Calm,
            };
            for (int frame = 0; frame < 120; frame++)
            {
                clock._time = frame * delta;
                yield return null;
            }

            var patch = new WeatherSurfacePatch(ocean);
            var previous = new Vector3[3];
            var previousNormal = new Vector3[3];
            var previousVelocity = new Vector3[3];
            float heightStep = 0f, normalStep = 0f, velocityStep = 0f;
            float lowBoat = float.PositiveInfinity, highBoat = float.NegativeInfinity, peakBoatSpeed = 0f;
            float minimumFoam = float.PositiveInfinity, peakWake = 0f;
            int foamSamples = 0, activeWakeSamples = 0;
            var fields = new StringBuilder("frame,clock,point,height_m,normal_x,normal_y,normal_z,velocity_x,velocity_y,velocity_z,calm,storm,turned\n");
            for (int frame = 0; frame <= 2820; frame++)
            {
                if (commands.TryGetValue(frame, out var weather))
                {
                    var weights = controller.WindWaveWeights;
                    controller.TransitionTo(weather);
                    Assert.That(controller.WindWaveWeights, Is.EqualTo(weights));
                }
                clock._time = (120 + frame) * delta;
                yield return null;
                if (frame == 1049) Assert.That(controller.WindWaveWeights.y, Is.GreaterThan(.995f));
                if (frame == 2039) Assert.That(controller.WindWaveWeights.z, Is.GreaterThan(.995f));
                Assert.That(swell.isActiveAndEnabled, Is.True);
                Assert.That(swell.WaveDirectionHeadingAngle, Is.EqualTo(swellHeading));
                if (frame >= 1050 && frame <= 2040) Assert.That(swell._weight, Is.GreaterThan(.795f));
                Assert.That(ocean._lodDataFoam, Is.SameAs(foam));
                Assert.That(ocean._lodDataDynWaves, Is.SameAs(wake));
                var weightsNow = controller.WindWaveWeights;
                var samples = patch.Read();
                for (int point = 0; point < previous.Length; point++)
                {
                    patch.Sample(samples, point, out var displacement, out var normal);
                    var velocity = (displacement - previous[point]) / delta;
                    Assert.That(float.IsFinite(displacement.y) && float.IsFinite(velocity.sqrMagnitude), Is.True);
                    Assert.That(normal.sqrMagnitude, Is.EqualTo(1f).Within(.001f));
                    if (frame > 1)
                    {
                        heightStep = Mathf.Max(heightStep, Mathf.Abs(displacement.y - previous[point].y));
                        normalStep = Mathf.Max(normalStep, Vector3.Angle(normal, previousNormal[point]));
                        velocityStep = Mathf.Max(velocityStep, (velocity - previousVelocity[point]).magnitude);
                        fields.AppendLine(FormattableString.Invariant(
                            $"{frame},{clock._time:R},{point},{displacement.y:R},{normal.x:R},{normal.y:R},{normal.z:R},{velocity.x:R},{velocity.y:R},{velocity.z:R},{weightsNow.x:R},{weightsNow.y:R},{weightsNow.z:R}"));
                    }
                    previous[point] = displacement;
                    previousNormal[point] = normal;
                    previousVelocity[point] = velocity;
                }

                float boatHeight = boat.transform.position.y;
                float boatSpeed = boat.Velocity.magnitude;
                Assert.That(float.IsFinite(boatHeight) && float.IsFinite(boatSpeed), Is.True);
                lowBoat = Mathf.Min(lowBoat, boatHeight);
                highBoat = Mathf.Max(highBoat, boatHeight);
                peakBoatSpeed = Mathf.Max(peakBoatSpeed, boatSpeed);
                if (frame % 30 == 0 || commands.ContainsKey(frame - 1))
                {
                    float localFoam = FieldPeak(foam.DataTexture);
                    float localWake = FieldPeak(wake.DataTexture);
                    minimumFoam = Mathf.Min(minimumFoam, localFoam);
                    peakWake = Mathf.Max(peakWake, localWake);
                    foamSamples++;
                    if (localWake > .0001f) activeWakeSamples++;
                }
            }

            string evidence = $"Evidence/P15-LiveWeather-{SystemInfo.graphicsDeviceType}";
            File.WriteAllText(evidence + ".csv", fields.ToString());
            File.WriteAllText(evidence + ".txt", FormattableString.Invariant(
                $"MaxStepHeightM={heightStep:R}; MaxStepNormalDeg={normalStep:R}; MaxStepVelocityMps={velocityStep:R}; BoatHeight={lowBoat:R}..{highBoat:R}; PeakBoatSpeed={peakBoatSpeed:R}; FoamPeakMin={minimumFoam:R}; FoamSamples={foamSamples}; WakePeak={peakWake:R}; ActiveWakeSamples={activeWakeSamples}\n"));
            Assert.That(controller.WindWaveWeights.x, Is.GreaterThan(.995f));
            Assert.That(minimumFoam, Is.GreaterThan(.01f));
            Assert.That(activeWakeSamples, Is.GreaterThan(foamSamples / 2));
            Assert.That(highBoat - lowBoat, Is.GreaterThan(.5f));
            Assert.That(Mathf.Max(Mathf.Abs(lowBoat), Mathf.Abs(highBoat)), Is.LessThan(12f));
            Assert.That(heightStep, Is.LessThanOrEqualTo(.065f));
            Assert.That(normalStep, Is.LessThanOrEqualTo(9.6f));
            Assert.That(velocityStep, Is.LessThanOrEqualTo(1.86f));
            Assert.That(swell._weight, Is.EqualTo(.2f).Within(.004f));

            demo.SetDynamicWeather(false);
            Assert.That(original.enabled, Is.True);
            Assert.That(demo.DynamicWeather, Is.False);
            Assert.That(sources.Any(source => source.isActiveAndEnabled), Is.False);
            Assert.That(ocean._lodDataFoam, Is.SameAs(foam));
        }
        finally
        {
            if (demo != null) demo.SetDynamicWeather(false);
            ocean.PopTimeProvider(clock);
            Object.Destroy(clock);
            Object.Destroy(fence.gameObject);
            Time.captureFramerate = previousCaptureRate;
            OceanRenderer.EnableGraphicsInBatchMode = previousGraphics;
        }
        yield return new ExitPlayMode();
    }

    [UnityTest, Timeout(240000)]
    public IEnumerator LargeWavesWeatherSteadyStatesMeasureHeightAndPeriod()
    {
        bool previousGraphics = OceanRenderer.EnableGraphicsInBatchMode;
        OceanRenderer.EnableGraphicsInBatchMode = true;
        EditorSceneManager.OpenScene("Assets/CrestPortDemos/Ocean_LargeWaves.unity");
        yield return new EnterPlayMode();
        var ocean = OceanRenderer.Instance;
        var demo = Object.FindAnyObjectByType<LargeWavesWeatherDemo>();
        var camera = Camera.main;
        camera.GetComponent<LargeWaveCameraRoute>().enabled = false;
        camera.transform.position = new Vector3(0f, 7f, 0f);
        var clock = ocean.gameObject.AddComponent<TimeProviderCustom>();
        clock._overrideTime = clock._overrideDeltaTime = clock._paused = true;
        ocean.PushTimeProvider(clock);
        try
        {
            const int steps = 960;
            const float interval = .25f;
            var report = new StringBuilder("240 s per steady state, 0.25 s sampling, three fixed LOD0 points.\n");
            var samples = new StringBuilder("weather,time_s,height_1_m,height_2_m,height_3_m\n");
            var significantHeights = new List<float>(3);
            foreach (StormTransition.Weather weather in Enum.GetValues(typeof(StormTransition.Weather)))
            {
                // Select an already settled state to measure its spectrum independently of transitions.
                demo.SetDynamicWeather(false);
                var serialized = new UnityEditor.SerializedObject(demo.Weather);
                serialized.FindProperty("_initialWeather").enumValueIndex = (int)weather;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                clock._time = 0f;
                demo.SetDynamicWeather(true);
                Assert.That(demo.DynamicWeather, Is.True);
                Assert.That(demo.Weather.TargetWeather, Is.EqualTo(weather));
                for (int i = 0; i < 12; i++) yield return null;

                var patch = new WeatherSurfacePatch(ocean);
                var heights = Enumerable.Range(0, 3).Select(_ => new float[steps + 1]).ToArray();
                for (int step = 0; step <= steps; step++)
                {
                    clock._time = step * interval;
                    yield return null;
                    var data = patch.Read();
                    for (int point = 0; point < 3; point++)
                    {
                        patch.Sample(data, point, out var displacement, out _);
                        Assert.That(float.IsFinite(displacement.y), Is.True);
                        heights[point][step] = displacement.y;
                    }
                    samples.AppendLine(FormattableString.Invariant(
                        $"{weather},{clock._time:R},{heights[0][step]:R},{heights[1][step]:R},{heights[2][step]:R}"));
                }
                var pooled = new List<float>();
                var periods = new List<float>();
                foreach (var series in heights)
                {
                    pooled.AddRange(CompletedWaves(series, interval, out var observedPeriods));
                    periods.AddRange(observedPeriods);
                }
                Assert.That(pooled.Count, Is.GreaterThanOrEqualTo(20));
                float h13 = HighestThird(pooled);
                significantHeights.Add(h13);
                report.AppendLine(FormattableString.Invariant(
                    $"{weather}: H1/3={h13:F3}m; waves={pooled.Count}; period={periods.Min():F2}..{periods.Max():F2}s; mean={periods.Average():F2}s"));
            }

            string evidence = $"Evidence/P15-WeatherEndpoints-{SystemInfo.graphicsDeviceType}";
            File.WriteAllText(evidence + ".txt", report.ToString());
            File.WriteAllText(evidence + ".csv", samples.ToString());
            Assert.That(significantHeights[1], Is.GreaterThan(significantHeights[0] * 1.25f));
            Assert.That(significantHeights[2], Is.GreaterThan(significantHeights[0] * 1.25f));
            Assert.That(significantHeights[1], Is.InRange(4f, 6f));
            Assert.That(significantHeights[2], Is.InRange(4f, 6f));
        }
        finally
        {
            demo.SetDynamicWeather(false);
            ocean.PopTimeProvider(clock);
            Object.Destroy(clock);
            OceanRenderer.EnableGraphicsInBatchMode = previousGraphics;
        }
        yield return new ExitPlayMode();
    }

    static float FieldPeak(RenderTexture texture)
    {
        var request = AsyncGPUReadback.Request(texture, 0, 0, texture.width, 0, texture.height, 0, 1, TextureFormat.RFloat);
        request.WaitForCompletion();
        Assert.That(request.hasError, Is.False);
        float peak = 0f;
        foreach (float value in request.GetData<float>())
        {
            if (!float.IsFinite(value)) Assert.Fail("Simulation texture contains a non-finite sample.");
            peak = Mathf.Max(peak, Mathf.Abs(value));
        }
        return peak;
    }

    sealed class WeatherSurfacePatch
    {
        readonly OceanRenderer _ocean;
        readonly RenderTexture _texture;
        readonly float _texel;
        readonly Vector3 _center;
        readonly int _left, _bottom, _width, _height;
        readonly Vector2Int[] _pixels;

        public WeatherSurfacePatch(OceanRenderer ocean)
        {
            _ocean = ocean;
            _texture = ocean._lodDataAnimWaves.DataTexture;
            var lod = ocean._lodTransform._renderData[0].Current;
            _texel = lod._texelWidth;
            _center = lod._posSnapped;
            var origin = new Vector2(_center.x, _center.z) - Vector2.one * (_texture.width * .5f * _texel);
            var points = new[] { new Vector2(-11f, -8f), new Vector2(11f, 9f), new Vector2(-12f, 10f) };
            _pixels = points.Select(point => Vector2Int.FloorToInt((point - origin) / _texel)).ToArray();
            _left = _pixels.Min(pixel => pixel.x) - 1;
            _bottom = _pixels.Min(pixel => pixel.y) - 1;
            _width = _pixels.Max(pixel => pixel.x) - _left + 2;
            _height = _pixels.Max(pixel => pixel.y) - _bottom + 2;
            Assert.That(_left, Is.GreaterThanOrEqualTo(0));
            Assert.That(_bottom, Is.GreaterThanOrEqualTo(0));
            Assert.That(_left + _width, Is.LessThanOrEqualTo(_texture.width));
            Assert.That(_bottom + _height, Is.LessThanOrEqualTo(_texture.height));
        }

        public Unity.Collections.NativeArray<Vector4> Read()
        {
            var lod = _ocean._lodTransform._renderData[0].Current;
            Assert.That(lod._texelWidth, Is.EqualTo(_texel));
            Assert.That(lod._posSnapped, Is.EqualTo(_center));
            var request = AsyncGPUReadback.Request(_texture, 0, _left, _width, _bottom, _height, 0, 1, TextureFormat.RGBAFloat);
            request.WaitForCompletion();
            Assert.That(request.hasError, Is.False);
            return request.GetData<Vector4>();
        }

        public void Sample(Unity.Collections.NativeArray<Vector4> data, int point, out Vector3 displacement, out Vector3 normal)
        {
            var pixel = _pixels[point];
            int index = (pixel.y - _bottom) * _width + pixel.x - _left;
            displacement = data[index];
            Vector3 tangentX = data[index + 1] - data[index - 1];
            Vector3 tangentZ = data[index + _width] - data[index - _width];
            tangentX.x += 2f * _texel;
            tangentZ.z += 2f * _texel;
            normal = Vector3.Cross(tangentZ, tangentX).normalized;
        }
    }

    [UnityTest, Timeout(180000)]
    public IEnumerator StormTransitionRetargetsWithoutReplacingNativeSources()
    {
        bool previousGraphics = OceanRenderer.EnableGraphicsInBatchMode;
        OceanRenderer.EnableGraphicsInBatchMode = true;
        EditorSceneManager.OpenScene("Assets/CrestPortDemos/Ocean_LargeWaves.unity");
        yield return new EnterPlayMode();

        var ocean = OceanRenderer.Instance;
        var original = Object.FindAnyObjectByType<ShapeFFT>();
        var camera = Camera.main;
        camera.GetComponent<LargeWaveCameraRoute>().enabled = false;
        camera.transform.position = new Vector3(0f, 7f, 0f);
        // This restoration control isolates the FFT field from the evolving boat wake.
        var oceanProperties = new UnityEditor.SerializedObject(ocean);
        bool previousDynamicWaves = ocean.CreateDynamicWaveSim;
        oceanProperties.FindProperty("_createDynamicWaveSim").boolValue = false;
        oceanProperties.ApplyModifiedPropertiesWithoutUndo();
        var fixture = new GameObject("Storm transition test");
        var clock = fixture.AddComponent<TimeProviderCustom>();
        clock._overrideTime = clock._overrideDeltaTime = clock._paused = true;
        clock._time = 1f;
        const float step = 1f / 60f;
        clock._deltaTime = step;
        ocean.PushTimeProvider(clock);

        var swellSpectrum = Object.Instantiate(original._spectrum);
        var windSpectrum = Object.Instantiate(original._spectrum);
        KeepOctaves(swellSpectrum, 10, OceanWaveSpectrum.NUM_OCTAVES);
        KeepOctaves(windSpectrum, 0, 10);
        try
        {
            var swell = AddStormSource(fixture.transform, "Swell", swellSpectrum, 100f, 0f, .25f);
            var calm = AddStormSource(fixture.transform, "Calm", windSpectrum, 25f, 0f, 1f);
            var storm = AddStormSource(fixture.transform, "Storm", windSpectrum, 100f, 0f, 0f);
            var turned = AddStormSource(fixture.transform, "Turned storm", windSpectrum, 100f, 90f, 0f);
            original.enabled = false;

            var driver = new GameObject("Weather driver");
            driver.transform.SetParent(fixture.transform);
            driver.SetActive(false);
            var transition = driver.AddComponent<StormTransition>();
            var properties = new UnityEditor.SerializedObject(transition);
            properties.FindProperty("_calm").objectReferenceValue = calm;
            properties.FindProperty("_storm").objectReferenceValue = storm;
            properties.FindProperty("_turnedStorm").objectReferenceValue = turned;
            properties.FindProperty("_settlingSeconds").floatValue = 3f;
            properties.ApplyModifiedPropertiesWithoutUndo();
            driver.SetActive(true);
            Assert.That(transition.isActiveAndEnabled, Is.True);
            for (int frame = 0; frame < 20; frame++) yield return null;
            var initial = ReadTransitionPatch(ocean);
            Assert.That(transition.WindWaveWeights, Is.EqualTo(Vector3.right));

            transition.TransitionTo(StormTransition.Weather.Storm);
            float maximumWeightStep = 0f;
            Vector3 previous = transition.WindWaveWeights;
            for (int frame = 0; frame < 40; frame++)
            {
                yield return null;
                maximumWeightStep = MeasureTransitionWeights(transition, swell, previous, maximumWeightStep);
                previous = transition.WindWaveWeights;
            }
            Assert.That(previous.y, Is.InRange(.2f, .9f));
            Vector3 preTurn = previous;
            transition.TransitionTo(StormTransition.Weather.TurnedStorm);
            Assert.That(transition.WindWaveWeights, Is.EqualTo(preTurn));

            // Freeze the entire ocean clock for a few updates without discarding the in-flight transition.
            clock._deltaTime = 0f;
            for (int i = 0; i < 4; i++) yield return null;
            Assert.That(transition.WindWaveWeights, Is.EqualTo(preTurn));
            clock._deltaTime = step;
            for (int frame = 0; frame < 240; frame++)
            {
                yield return null;
                maximumWeightStep = MeasureTransitionWeights(transition, swell, previous, maximumWeightStep);
                previous = transition.WindWaveWeights;
            }
            var turnedSurface = ReadTransitionPatch(ocean);
            Assert.That(previous.z, Is.GreaterThan(.999f));

            transition.TransitionTo(StormTransition.Weather.Storm);
            for (int frame = 0; frame < 240; frame++) yield return null;
            var stormSurface = ReadTransitionPatch(ocean);
            Assert.That(transition.WindWaveWeights.y, Is.GreaterThan(.999f));
            transition.TransitionTo(StormTransition.Weather.Calm);
            for (int frame = 0; frame < 300; frame++) yield return null;
            var restored = ReadTransitionPatch(ocean);

            float stormChange = initial.Zip(stormSurface, (a, b) => (a - b).magnitude).Max();
            float headingChange = stormSurface.Zip(turnedSurface, (a, b) => (a - b).magnitude).Max();
            float restoreError = initial.Zip(restored, (a, b) => (a - b).magnitude).Max();
            File.WriteAllText($"Evidence/P15-StormTransition-{SystemInfo.graphicsDeviceType}.txt", FormattableString.Invariant(
                $"Retarget weights={preTurn}; Max weight step={maximumWeightStep:R}; Storm change={stormChange:R} m; Heading change={headingChange:R} m; Calm restore={restoreError:R} m\n"));
            Assert.That(maximumWeightStep, Is.LessThan(.04f));
            Assert.That(stormChange, Is.GreaterThan(.01f));
            Assert.That(headingChange, Is.GreaterThan(.01f));
            Assert.That(restoreError, Is.LessThan(.002f));
            Assert.That(transition.WindWaveWeights.x, Is.GreaterThan(.999f));
            Assert.That(calm.isActiveAndEnabled && storm.isActiveAndEnabled && turned.isActiveAndEnabled, Is.True);
        }
        finally
        {
            ocean.PopTimeProvider(clock);
            fixture.SetActive(false);
            Object.Destroy(fixture);
            Object.Destroy(swellSpectrum);
            Object.Destroy(windSpectrum);
            original.enabled = true;
            oceanProperties.Update();
            oceanProperties.FindProperty("_createDynamicWaveSim").boolValue = previousDynamicWaves;
            oceanProperties.ApplyModifiedPropertiesWithoutUndo();
            OceanRenderer.EnableGraphicsInBatchMode = previousGraphics;
        }
        yield return new ExitPlayMode();
    }

    static float MeasureTransitionWeights(StormTransition transition, ShapeFFT swell, Vector3 previous, float maximumStep)
    {
        var weights = transition.WindWaveWeights;
        Assert.That(weights.x + weights.y + weights.z, Is.EqualTo(1f).Within(.0001f));
        Assert.That(Mathf.Min(weights.x, weights.y, weights.z), Is.GreaterThanOrEqualTo(0f));
        Assert.That(swell._weight, Is.EqualTo(.25f));
        return Mathf.Max(maximumStep, (weights - previous).magnitude);
    }

    static void KeepOctaves(OceanWaveSpectrum spectrum, int first, int end)
    {
        var properties = new UnityEditor.SerializedObject(spectrum);
        var disabled = properties.FindProperty("_powerDisabled");
        for (int octave = 0; octave < disabled.arraySize; octave++)
            disabled.GetArrayElementAtIndex(octave).boolValue = octave < first || octave >= end;
        properties.ApplyModifiedPropertiesWithoutUndo();
    }

    static ShapeFFT AddStormSource(Transform parent, string name, OceanWaveSpectrum spectrum, float wind, float heading, float weight)
    {
        var source = new GameObject(name);
        source.SetActive(false);
        source.transform.SetParent(parent);
        var shape = source.AddComponent<ShapeFFT>();
        shape._spectrum = spectrum;
        shape._overrideGlobalWindSpeed = shape._overrideGlobalWindDirection = shape._overrideGlobalWindTurbulence = true;
        shape._windSpeed = wind;
        shape._waveDirectionHeadingAngle = heading;
        shape._weight = weight;
        source.SetActive(true);
        return shape;
    }

    static Vector4[] ReadTransitionPatch(OceanRenderer ocean)
    {
        var target = ocean._lodDataAnimWaves.DataTexture;
        var request = AsyncGPUReadback.Request(target, 0, target.width / 2 - 54, 16, target.height / 2 - 54, 16, 0, 1, TextureFormat.RGBAFloat);
        request.WaitForCompletion();
        Assert.That(request.hasError, Is.False);
        return request.GetData<Vector4>().ToArray();
    }

    [UnityTest]
    public IEnumerator StormWindChangesNativeDisplacementAndRestores()
    {
        bool previousGraphics = OceanRenderer.EnableGraphicsInBatchMode;
        OceanRenderer.EnableGraphicsInBatchMode = true;
        EditorSceneManager.OpenScene("Assets/CrestPortDemos/Ocean_Storm.unity");
        yield return new EnterPlayMode();
        var ocean = OceanRenderer.Instance;
        var fft = Object.FindAnyObjectByType<ShapeFFT>();
        Assert.That(fft, Is.Not.Null);
        Assert.That(fft._overrideGlobalWindSpeed, Is.False);
        Assert.That(ocean._lodDataFoam, Is.Not.Null, "Use the original Storm simulation configuration.");
        float originalWind = ocean._globalWindSpeed;
        var clock = ocean.gameObject.AddComponent<TimeProviderCustom>();
        clock._overrideTime = clock._overrideDeltaTime = true;
        clock._time = 1f;
        ocean.PushTimeProvider(clock);
        try
        {
            Assert.That(originalWind, Is.EqualTo(100f));
            for (int frame = 0; frame < 12; frame++) yield return null;
            var baseline = ReadDisplacement(ocean, fft, originalWind);

            ocean._globalWindSpeed = 25f;
            for (int frame = 0; frame < 12; frame++) yield return null;
            var reduced = ReadDisplacement(ocean, fft, 25f);

            ocean._globalWindSpeed = originalWind;
            for (int frame = 0; frame < 12; frame++) yield return null;
            var restored = ReadDisplacement(ocean, fft, originalWind);
            Assert.That(reduced.Length, Is.EqualTo(baseline.Length));
            Assert.That(restored.Length, Is.EqualTo(baseline.Length));

            float originalPeak = 0f, reducedPeak = 0f, maxChange = 0f, maxRestore = 0f;
            for (int i = 0; i < baseline.Length; i++)
            {
                originalPeak = Mathf.Max(originalPeak, Mathf.Abs(baseline[i].y));
                reducedPeak = Mathf.Max(reducedPeak, Mathf.Abs(reduced[i].y));
                maxChange = Mathf.Max(maxChange, ((Vector3)(baseline[i] - reduced[i])).magnitude);
                maxRestore = Mathf.Max(maxRestore, ((Vector3)(baseline[i] - restored[i])).magnitude);
            }
            string result = FormattableString.Invariant($"API={SystemInfo.graphicsDeviceType}; samples={baseline.Length}; time=1; wind={originalWind}->25->{originalWind}; originalHeightPeak={originalPeak:R}; reducedHeightPeak={reducedPeak:R}; maxDisplacementChange={maxChange:R}; maxRestore={maxRestore:R}");
            File.WriteAllText($"Evidence/P12-StormWind-{SystemInfo.graphicsDeviceType}.txt", result + "\n");
            Assert.That(originalPeak, Is.GreaterThan(.01f), result);
            Assert.That(reducedPeak, Is.LessThan(originalPeak), result);
            Assert.That(maxChange, Is.GreaterThan(.01f), result);
            Assert.That(maxRestore, Is.LessThanOrEqualTo(.001f), result);
        }
        finally
        {
            ocean._globalWindSpeed = originalWind;
            ocean.PopTimeProvider(clock);
            Object.Destroy(clock);
            OceanRenderer.EnableGraphicsInBatchMode = previousGraphics;
        }
        yield return new ExitPlayMode();
    }

    [UnityTest, Timeout(180000)]
    public IEnumerator FixedWeatherMeasuresFrameToFrameSurfaceChanges()
    {
        bool previousGraphics = OceanRenderer.EnableGraphicsInBatchMode;
        OceanRenderer.EnableGraphicsInBatchMode = true;
        EditorSceneManager.OpenScene("Assets/CrestPortDemos/Ocean_LargeWaves.unity");
        yield return new EnterPlayMode();
        var ocean = OceanRenderer.Instance;
        var camera = Camera.main;
        camera.GetComponent<LargeWaveCameraRoute>().enabled = false;
        camera.transform.position = new Vector3(0f, 7f, 0f);
        float previousWind = ocean._globalWindSpeed;
        const float stepSeconds = 1f / 60f;
        var clock = ocean.gameObject.AddComponent<TimeProviderCustom>();
        clock._overrideTime = clock._overrideDeltaTime = clock._paused = true;
        clock._deltaTime = stepSeconds;
        ocean.PushTimeProvider(clock);
        try
        {
            // Sample the same undisplaced locations well outside the boat's wake.
            var points = new[] { new Vector2(-11f, -8f), new Vector2(11f, 9f), new Vector2(-12f, 10f) };
            var csv = new StringBuilder("wind_kph,time_s,x_m,z_m,height_m,normal_x,normal_y,normal_z,velocity_x,velocity_y,velocity_z\n");
            foreach (float wind in new[] { 25f, previousWind })
            {
                ocean._globalWindSpeed = wind;
                const int warmupFrames = 120;
                for (int frame = 0; frame < warmupFrames; frame++)
                {
                    clock._time = frame * stepSeconds;
                    yield return null;
                }

                var target = ocean._lodDataAnimWaves.DataTexture;
                var lod = ocean._lodTransform._renderData[0].Current;
                float texel = lod._texelWidth;
                var origin = new Vector2(lod._posSnapped.x, lod._posSnapped.z) - Vector2.one * (target.width * .5f * texel);
                var pixels = points.Select(point => Vector2Int.FloorToInt((point - origin) / texel)).ToArray();
                int left = pixels.Min(pixel => pixel.x) - 1, bottom = pixels.Min(pixel => pixel.y) - 1;
                int width = pixels.Max(pixel => pixel.x) - left + 2, height = pixels.Max(pixel => pixel.y) - bottom + 2;
                Assert.That(left, Is.GreaterThanOrEqualTo(0));
                Assert.That(bottom, Is.GreaterThanOrEqualTo(0));
                Assert.That(left + width, Is.LessThanOrEqualTo(target.width));
                Assert.That(bottom + height, Is.LessThanOrEqualTo(target.height));
                var previous = new Vector3[points.Length];
                float minimumHeight = float.PositiveInfinity, maximumHeight = float.NegativeInfinity;

                // Twenty seconds at the transition test's 60 Hz cadence.
                for (int frame = 0; frame <= 1200; frame++)
                {
                    clock._time = (warmupFrames + frame) * stepSeconds;
                    yield return null;
                    var current = ocean._lodTransform._renderData[0].Current;
                    Assert.That(current._texelWidth, Is.EqualTo(texel));
                    Assert.That(current._posSnapped, Is.EqualTo(lod._posSnapped));
                    var request = AsyncGPUReadback.Request(target, 0, left, width, bottom, height, 0, 1, TextureFormat.RGBAFloat);
                    request.WaitForCompletion();
                    Assert.That(request.hasError, Is.False);
                    var data = request.GetData<Vector4>();
                    for (int point = 0; point < pixels.Length; point++)
                    {
                        var pixel = pixels[point];
                        int index = (pixel.y - bottom) * width + pixel.x - left;
                        Vector3 displacement = data[index];
                        Vector3 tangentX = data[index + 1] - data[index - 1];
                        Vector3 tangentZ = data[index + width] - data[index - width];
                        tangentX.x += 2f * texel;
                        tangentZ.z += 2f * texel;
                        Vector3 normal = Vector3.Cross(tangentZ, tangentX).normalized;
                        Vector3 velocity = (displacement - previous[point]) / stepSeconds;
                        previous[point] = displacement;
                        if (frame == 0) continue;
                        Assert.That(float.IsFinite(displacement.y) && float.IsFinite(velocity.sqrMagnitude), Is.True);
                        Assert.That(normal.sqrMagnitude, Is.EqualTo(1f).Within(.001f));
                        minimumHeight = Mathf.Min(minimumHeight, displacement.y);
                        maximumHeight = Mathf.Max(maximumHeight, displacement.y);
                        var position = origin + ((Vector2)pixel + Vector2.one * .5f) * texel;
                        csv.AppendLine(FormattableString.Invariant(
                            $"{wind:R},{clock._time:R},{position.x:R},{position.y:R},{displacement.y:R},{normal.x:R},{normal.y:R},{normal.z:R},{velocity.x:R},{velocity.y:R},{velocity.z:R}"));
                    }
                }
                Assert.That(maximumHeight - minimumHeight, Is.GreaterThan(.01f));
            }
            File.WriteAllText($"Evidence/P15-FixedWeather-{SystemInfo.graphicsDeviceType}.csv", csv.ToString());
        }
        finally
        {
            ocean._globalWindSpeed = previousWind;
            ocean.PopTimeProvider(clock);
            Object.Destroy(clock);
            OceanRenderer.EnableGraphicsInBatchMode = previousGraphics;
        }
        yield return new ExitPlayMode();
    }

    [UnityTest, Timeout(180000)]
    public IEnumerator LargeWavesSpectrumMeetsMeasuredHeightTarget()
    {
        bool previousGraphics = OceanRenderer.EnableGraphicsInBatchMode;
        OceanRenderer.EnableGraphicsInBatchMode = true;
        EditorSceneManager.OpenScene("Assets/CrestPortDemos/Ocean_LargeWaves.unity");
        yield return new EnterPlayMode();
        var ocean = OceanRenderer.Instance;
        var fft = Object.FindAnyObjectByType<ShapeFFT>();
        var camera = Camera.main;
        camera.GetComponent<LargeWaveCameraRoute>().enabled = false;
        camera.transform.position = new Vector3(0, 7, 0);
        var clock = ocean.gameObject.AddComponent<TimeProviderCustom>();
        clock._overrideTime = clock._overrideDeltaTime = clock._paused = true;
        ocean.PushTimeProvider(clock);
        try
        {
            Assert.That(fft._spectrum, Is.Not.Null);
            Assert.That(ocean._lodDataFoam, Is.Not.Null);
            Assert.That(Object.FindAnyObjectByType<BoatProbes>(), Is.Not.Null);
            for (int frame = 0; frame < 12; frame++) yield return null;

            const float interval = .25f;
            const int steps = 960;
            var points = new[] { new Vector2(-6, -5), Vector2.zero, new Vector2(6, 5) };
            var heights = points.Select(_ => new float[steps + 1]).ToArray();
            var target = ocean._lodDataAnimWaves.DataTexture;
            var lod = ocean._lodTransform._renderData[0].Current;
            var origin = new Vector2(lod._posSnapped.x, lod._posSnapped.z) - Vector2.one * (target.width * .5f * lod._texelWidth);
            var pixels = points.Select(point => Vector2Int.FloorToInt((point - origin) / lod._texelWidth)).ToArray();
            int left = pixels.Min(pixel => pixel.x), bottom = pixels.Min(pixel => pixel.y);
            int width = pixels.Max(pixel => pixel.x) - left + 1, height = pixels.Max(pixel => pixel.y) - bottom + 1;
            Assert.That(left, Is.GreaterThanOrEqualTo(0));
            Assert.That(bottom, Is.GreaterThanOrEqualTo(0));
            Assert.That(left + width, Is.LessThanOrEqualTo(target.width));
            Assert.That(bottom + height, Is.LessThanOrEqualTo(target.height));

            for (int step = 0; step <= steps; step++)
            {
                clock._time = step * interval;
                yield return null;
                Assert.That(BuildCommandBufferBase._lastUpdateFrame, Is.EqualTo(OceanRenderer.FrameCount - 1).Or.EqualTo(OceanRenderer.FrameCount));
                var request = AsyncGPUReadback.Request(target, 0, left, width, bottom, height, 0, 1, TextureFormat.RGBAFloat);
                request.WaitForCompletion();
                Assert.That(request.hasError, Is.False);
                var data = request.GetData<Vector4>();
                for (int point = 0; point < points.Length; point++)
                {
                    int index = (pixels[point].y - bottom) * width + pixels[point].x - left;
                    float displacement = data[index].y;
                    Assert.That(float.IsFinite(displacement), Is.True);
                    heights[point][step] = displacement;
                }
            }

            var report = new StringBuilder();
            report.AppendLine(FormattableString.Invariant(
                $"Wind={fft.WindSpeed * 3.6f:R} km/h; Heading={ocean.WindDirectionAngle:R}; SpectrumMultiplier={fft._spectrum._multiplier:R}; Duration={steps * interval:R}s; Interval={interval:R}s"));
            report.AppendLine("Fixed undisplaced LOD0 texel positions. Upcrossings of each series mean bound full waves. H1/3 is the mean of the highest third.");
            var pooled = new List<float>();
            for (int point = 0; point < points.Length; point++)
            {
                var waveHeights = CompletedWaves(heights[point], interval, out var periods);
                Assert.That(waveHeights.Count, Is.GreaterThanOrEqualTo(10));
                pooled.AddRange(waveHeights);
                var position = origin + (new Vector2(pixels[point].x, pixels[point].y) + Vector2.one * .5f) * lod._texelWidth;
                report.AppendLine(FormattableString.Invariant(
                    $"Point={position}; Waves={waveHeights.Count}; H1/3={HighestThird(waveHeights):F3}m; MinPeriod={periods.Min():F2}s; MaxPeriod={periods.Max():F2}s"));
            }
            float significantHeight = HighestThird(pooled);
            report.AppendLine(FormattableString.Invariant($"PooledWaves={pooled.Count}; PooledH1/3={significantHeight:F3}m"));
            string output = $"Evidence/P13-LargeWaves-{SystemInfo.graphicsDeviceType}";
            File.WriteAllText(output + ".txt", report.ToString());
            File.WriteAllLines(output + ".csv", new[] { "time_s,height_1_m,height_2_m,height_3_m" }.Concat(
                Enumerable.Range(0, steps + 1).Select(step => FormattableString.Invariant(
                    $"{step * interval:R},{heights[0][step]:R},{heights[1][step]:R},{heights[2][step]:R}"))));
            Assert.That(significantHeight, Is.InRange(4f, 6f), report.ToString());
        }
        finally
        {
            ocean.PopTimeProvider(clock);
            Object.Destroy(clock);
            OceanRenderer.EnableGraphicsInBatchMode = previousGraphics;
        }
        yield return new ExitPlayMode();
    }

    [UnityTest, Timeout(180000)]
    public IEnumerator LargeWavesCameraRouteShowsBoatFoamAndLodChanges()
    {
        bool previousGraphics = OceanRenderer.EnableGraphicsInBatchMode;
        int previousCaptureRate = Time.captureFramerate;
        OceanRenderer.EnableGraphicsInBatchMode = true;
        EditorSceneManager.OpenScene("Assets/CrestPortDemos/Ocean_LargeWaves.unity");
        yield return new EnterPlayMode();
        var ocean = OceanRenderer.Instance;
        var camera = Camera.main;
        var route = camera.GetComponent<LargeWaveCameraRoute>();
        var boat = Object.FindAnyObjectByType<BoatProbes>();
        var target = new RenderTexture(640, 360, 24, RenderTextureFormat.ARGB32);
        var fence = new GameObject("Boat query pacing").AddComponent<BoatProbesQueryFence>();
        string prefix = $"Evidence/P13-LargeWaves-Route-{SystemInfo.graphicsDeviceType}";
        try
        {
            Time.captureFramerate = 60;
            camera.aspect = 16f / 9f;
            Assert.That(target.Create(), Is.True);
            route.enabled = false;
            route.enabled = true;
            float start = Time.time;
            float minimumBoat = float.PositiveInfinity, maximumBoat = float.NegativeInfinity;
            float lowestView = float.PositiveInfinity, highestView = float.NegativeInfinity;
            float smallestScale = float.PositiveInfinity, largestScale = 0;
            float foamPeak = 0;
            int wetFrames = 0, captures = 0;
            float[] captureTimes = { 1, 7, 14 };
            string[] labels = { "NearSurface", "Underwater", "Overview" };

            while (Time.time - start < 15f)
            {
                yield return null;
                float elapsed = Time.time - start;
                minimumBoat = Mathf.Min(minimumBoat, boat.transform.position.y);
                maximumBoat = Mathf.Max(maximumBoat, boat.transform.position.y);
                lowestView = Mathf.Min(lowestView, ocean.ViewerHeightAboveWater);
                highestView = Mathf.Max(highestView, ocean.ViewerHeightAboveWater);
                smallestScale = Mathf.Min(smallestScale, ocean.Scale);
                largestScale = Mathf.Max(largestScale, ocean.Scale);
                if (boat.InWater) wetFrames++;

                if (captures >= captureTimes.Length || elapsed < captureTimes[captures]) continue;
                CaptureLargeWaves(camera, target, $"{prefix}-{labels[captures]}.png");
                if (captures < 2)
                {
                    var foam = AsyncGPUReadback.Request(ocean._lodDataFoam.DataTexture, 0, TextureFormat.RFloat);
                    foam.WaitForCompletion();
                    Assert.That(foam.hasError, Is.False);
                    foreach (float value in foam.GetData<float>(0))
                    {
                        Assert.That(float.IsFinite(value), Is.True);
                        foamPeak = Mathf.Max(foamPeak, value);
                    }
                }
                captures++;
            }

            File.WriteAllText(prefix + ".txt", FormattableString.Invariant(
                $"BoatRange={minimumBoat:F3}..{maximumBoat:F3} m; WetFrames={wetFrames}; ViewerRelativeHeight={lowestView:F3}..{highestView:F3} m; LodScale={smallestScale:R}..{largestScale:R}; FoamLod0Peak={foamPeak:R}; Captures={captures}\n"));
            Assert.That(captures, Is.EqualTo(3));
            Assert.That(lowestView, Is.LessThan(-1f));
            Assert.That(highestView, Is.GreaterThan(40f));
            Assert.That(largestScale, Is.GreaterThan(smallestScale));
            Assert.That(wetFrames, Is.GreaterThan(30));
            Assert.That(maximumBoat - minimumBoat, Is.GreaterThan(.5f));
            Assert.That(Mathf.Max(Mathf.Abs(minimumBoat), Mathf.Abs(maximumBoat)), Is.LessThan(12f));
            Assert.That(foamPeak, Is.GreaterThan(.01f));
        }
        finally
        {
            target.Release();
            Object.Destroy(target);
            Object.Destroy(fence.gameObject);
            Time.captureFramerate = previousCaptureRate;
            OceanRenderer.EnableGraphicsInBatchMode = previousGraphics;
        }
        yield return new ExitPlayMode();
    }

    static void CaptureLargeWaves(Camera camera, RenderTexture target, string path)
    {
        RenderPipeline.SubmitRenderRequest(camera, new UnityEngine.Rendering.Universal.UniversalRenderPipeline.SingleCameraRequest
        {
            destination = target,
        });
        var previous = RenderTexture.active;
        var image = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
        try
        {
            RenderTexture.active = target;
            image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
            image.Apply();
            File.WriteAllBytes(path, image.EncodeToPNG());
            Assert.That(image.GetPixels32().Count(pixel => pixel.r > 245 && pixel.g < 10 && pixel.b > 245), Is.Zero);
        }
        finally
        {
            RenderTexture.active = previous;
            Object.Destroy(image);
        }
    }

    static List<float> CompletedWaves(float[] samples, float interval, out List<float> periods)
    {
        var waves = new List<float>();
        periods = new List<float>();
        float mean = samples.Average();
        float start = -1, minimum = mean, maximum = mean;
        for (int index = 1; index < samples.Length; index++)
        {
            float current = samples[index];
            float previous = samples[index - 1];
            if (previous <= mean && current > mean)
            {
                float crossing = (index - 1 + (mean - previous) / (current - previous)) * interval;
                if (start >= 0)
                {
                    waves.Add(maximum - minimum);
                    periods.Add(crossing - start);
                }
                start = crossing;
                minimum = maximum = mean;
            }
            minimum = Mathf.Min(minimum, current);
            maximum = Mathf.Max(maximum, current);
        }
        return waves;
    }

    static float HighestThird(List<float> heights)
        => heights.OrderByDescending(height => height).Take(Mathf.CeilToInt(heights.Count / 3f)).Average();

    static Vector4[] ReadDisplacement(OceanRenderer ocean, ShapeFFT fft, float wind)
    {
        Assert.That(fft.WindSpeed, Is.EqualTo(wind / 3.6f).Within(.0001f));
        Assert.That(ocean.CurrentTime, Is.EqualTo(1f));
        var readback = AsyncGPUReadback.Request(ocean._lodDataAnimWaves.DataTexture, 0, TextureFormat.RGBAFloat);
        readback.WaitForCompletion();
        Assert.That(readback.hasError, Is.False);
        var samples = readback.GetData<Vector4>(0).ToArray();
        Assert.That(samples.Length, Is.GreaterThan(0));
        foreach (var sample in samples)
            if (!float.IsFinite(sample.x) || !float.IsFinite(sample.y) || !float.IsFinite(sample.z))
                Assert.Fail("Storm FFT generated non-finite displacement.");
        return samples;
    }
}

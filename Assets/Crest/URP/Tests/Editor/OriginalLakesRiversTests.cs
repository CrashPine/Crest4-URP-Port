// Crest 4 URP port. MIT; see LICENSE.Crest.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Crest;
using Crest.URP;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.TestTools;
using Object=UnityEngine.Object;
public class OriginalLakesRiversTests
{
    RenderTexture _target; string _stem; Vector3 _position; Quaternion _rotation; int _capture;float _scale;
    Vector4[] Read(RenderTexture texture,bool depth=false)
    {
        var read=AsyncGPUReadback.Request(texture,0,TextureFormat.RGBAFloat);read.WaitForCompletion();Assert.That(read.hasError,Is.False);Assert.That(read.layerCount,Is.EqualTo(7));
        var values=Enumerable.Range(0,read.layerCount).SelectMany(i=>read.GetData<Vector4>(i).ToArray()).ToArray();Assert.That(values.All(v=>(float.IsFinite(v.x)||(depth&&float.IsNegativeInfinity(v.x)))&&float.IsFinite(v.y)&&float.IsFinite(v.z)&&float.IsFinite(v.w)),Is.True);return values;
    }
    Color32[] Capture(Camera camera,string state)
    {
        camera.transform.SetPositionAndRotation(_position,_rotation);
        RenderPipeline.SubmitRenderRequest(camera,new UniversalRenderPipeline.SingleCameraRequest{destination=_target});var previous=RenderTexture.active;var cpu=new Texture2D(640,360,TextureFormat.RGBA32,false);
        try{RenderTexture.active=_target;cpu.ReadPixels(new Rect(0,0,640,360),0,0);cpu.Apply();var pixels=cpu.GetPixels32();File.WriteAllBytes(_stem+"-"+state+".png",cpu.EncodeToPNG());Assert.That(pixels.Count(c=>c.r>245&&c.g<10&&c.b>245),Is.Zero);return pixels;}
        finally{RenderTexture.active=previous;Object.DestroyImmediate(cpu);}
    }

    [UnityTest, Timeout(240000)]
    public IEnumerator PortEstuaryRouteAndNativeSections()
    {
        bool graphics = OceanRenderer.EnableGraphicsInBatchMode;
        _capture = Time.captureFramerate;
        _scale = Time.timeScale;
        OceanRenderer.EnableGraphicsInBatchMode = true;
        EditorSceneManager.OpenScene("Assets/CrestPortDemos/River_Estuary.unity");
        yield return new EnterPlayMode();
        var ocean = OceanRenderer.Instance;
        var camera = Camera.main;
        var route = camera.GetComponent<EstuaryCameraRoute>();
        string directory = $"Builds/P14-EstuaryTuned/{SystemInfo.graphicsDeviceVendorID:x4}-{SystemInfo.graphicsDeviceType}";
        Directory.CreateDirectory(directory);
        _stem = directory + "/estuary";
        var clock = new GameObject("Estuary clock").AddComponent<TimeProviderCustom>();
        clock._overrideTime = true;
        ocean.PushTimeProvider(clock);
        _target = new RenderTexture(640, 360, 24, RenderTextureFormat.ARGB32);
        try
        {
            Assert.That(route, Is.Not.Null);
            Assert.That(ocean.OceanMaterial.name, Is.EqualTo("River_Estuary"));
            Assert.That(ocean._simSettingsFoam._shorelineFoamStrength, Is.GreaterThan(0f));
            camera.aspect = 16f / 9f;
            Assert.That(_target.Create(), Is.True);
            Time.captureFramerate = 60;
            Time.timeScale = 1;
            ocean.ViewCamera = camera;
            route.enabled = false;
            route.SetProgress(0f);
            for (int i = 0; i < 120; i++)
            {
                clock._time = i / 60f;
                yield return null;
            }

            route.enabled = true;
            int frames = Mathf.RoundToInt(route.Duration * 12);
            int first = Time.frameCount + 1;
            var start = camera.transform.position;
            for (int i = 0; i < frames; i++)
            {
                while (Time.frameCount < first + i * 5)
                {
                    clock._time = 2f + (Time.frameCount - first + 1) / 60f;
                    yield return null;
                }
                _position = camera.transform.position;
                _rotation = camera.transform.rotation;
                Capture(camera, $"route-{i:D4}");
            }
            Assert.That(Vector3.Distance(start, camera.transform.position), Is.GreaterThan(120f));

            route.enabled = false;
            var report = new StringBuilder("section,offset_m,x,z,lod,texel_m,depth_m,flow_x,flow_z,foam,wave_rms_m\n");
            for (int section = 0; section < 3; section++)
            {
                route.SetProgress(section * .5f);
                for (int warm = 0; warm < 60; warm++)
                {
                    clock._time += 1f / 60f;
                    yield return null;
                }
                // LOD0 spans only 32 m at the river pose. The next cascade covers the full 64 m survey.
                const int slice = 1;
                var lod = ocean._lodTransform._renderData[slice].Current;
                var depth = ocean._lodDataSeaDepths.DataTexture;
                var flow = ocean._lodDataFlow.DataTexture;
                var wave = ocean._lodDataAnimWaves.DataTexture;
                var foam = ocean._lodDataFoam.DataTexture;
                Vector3 side = camera.transform.right;
                const int halfSamples = 64;
                const float offsetStep = .5f;
                var positions = Enumerable.Range(-halfSamples, 2 * halfSamples + 1)
                    .Select(i => camera.transform.position + offsetStep * i * side).ToArray();
                var origin = lod._posSnapped - Vector3.one * (depth.width * .5f * lod._texelWidth);
                var pixels = positions.Select(p => new Vector2Int(Mathf.FloorToInt((p.x - origin.x) / lod._texelWidth),
                    Mathf.FloorToInt((p.z - origin.z) / lod._texelWidth))).ToArray();
                int left = pixels.Min(p => p.x), bottom = pixels.Min(p => p.y);
                int width = pixels.Max(p => p.x) - left + 1, height = pixels.Max(p => p.y) - bottom + 1;
                Assert.That(left, Is.GreaterThanOrEqualTo(0));
                Assert.That(bottom, Is.GreaterThanOrEqualTo(0));
                Assert.That(left + width, Is.LessThanOrEqualTo(depth.width));
                Assert.That(bottom + height, Is.LessThanOrEqualTo(depth.height));
                var indices = pixels.Select(p => (p.y - bottom) * width + p.x - left).ToArray();
                var depths = ReadEstuaryStrip(depth, slice, left, bottom, width, height);
                var flows = ReadEstuaryStrip(flow, slice, left, bottom, width, height);
                var foams = ReadEstuaryStrip(foam, slice, left, bottom, width, height);
                var sumSquares = new float[positions.Length];
                const int steps = 32;
                for (int sample = 0; sample < steps; sample++)
                {
                    clock._time += .125f;
                    yield return null;
                    var waves = ReadEstuaryStrip(wave, slice, left, bottom, width, height);
                    for (int i = 0; i < positions.Length; i++) sumSquares[i] += waves[indices[i]].y * waves[indices[i]].y;
                }
                float centerDepth = 0f;
                for (int i = 0; i < positions.Length; i++)
                {
                    int index = indices[i];
                    float waterDepth = ocean.SeaLevel - depths[index].x + depths[index].y;
                    if (i == halfSamples) centerDepth = waterDepth;
                    report.AppendLine(FormattableString.Invariant(
                        $"{section},{offsetStep * (i - halfSamples):R},{positions[i].x:R},{positions[i].z:R},{slice},{lod._texelWidth:R},{waterDepth:R},{flows[index].x:R},{flows[index].y:R},{foams[index].x:R},{Mathf.Sqrt(sumSquares[i] / steps):R}"));
                }
                Assert.That(float.IsFinite(centerDepth) && centerDepth > 0f, Is.True,
                    $"Section {section} must have a finite wet center sample, measured {centerDepth:R} m.");
            }
            File.WriteAllText(directory + "/sections.csv", report.ToString());
        }
        finally
        {
            ocean.PopTimeProvider(clock);
            Object.Destroy(clock.gameObject);
            _target.Release();
            Object.Destroy(_target);
            Time.captureFramerate = _capture;
            Time.timeScale = _scale;
            OceanRenderer.EnableGraphicsInBatchMode = graphics;
        }
        yield return new ExitPlayMode();
    }

    static Vector4[] ReadEstuaryStrip(RenderTexture target, int slice, int left, int bottom, int width, int height)
    {
        var request = AsyncGPUReadback.Request(target, 0, left, width, bottom, height, slice, 1, TextureFormat.RGBAFloat);
        request.WaitForCompletion();
        Assert.That(request.hasError, Is.False);
        return request.GetData<Vector4>().ToArray();
    }

    [UnityTest, Timeout(240000)]
    public IEnumerator PortEstuaryOffshoreAttenuationProfile()
    {
        bool graphics = OceanRenderer.EnableGraphicsInBatchMode;
        _capture = Time.captureFramerate;
        _scale = Time.timeScale;
        OceanRenderer.EnableGraphicsInBatchMode = true;
        EditorSceneManager.OpenScene("Assets/CrestPortDemos/River_Estuary.unity");
        yield return new EnterPlayMode();
        var ocean = OceanRenderer.Instance;
        var camera = Camera.main;
        var route = camera.GetComponent<EstuaryCameraRoute>();
        var offshore = Object.FindObjectsByType<ShapeFFT>().Single(shape => shape.name == "Waves");
        var locals = Object.FindObjectsByType<ShapeFFT>().Where(shape => shape != offshore && shape.isActiveAndEnabled).ToArray();
        var spectrum = offshore._spectrum;
        float shallowWeight = offshore._respectShallowWaterAttenuation;
        float wind = offshore._windSpeed;
        int resolution = offshore._resolution;
        var clock = ocean.gameObject.AddComponent<TimeProviderCustom>();
        clock._overrideTime = clock._overrideDeltaTime = clock._paused = true;
        ocean.PushTimeProvider(clock);
        try
        {
            Assert.That(spectrum.name, Is.EqualTo("River_EstuarySpectrum"));
            Assert.That(wind, Is.EqualTo(48f));
            Assert.That(ocean._simSettingsAnimatedWaves.MaximumAttenuationDepth, Is.EqualTo(2f));
            Time.timeScale = 0;
            route.enabled = false;
            ocean.ViewCamera = camera;
            foreach (var local in locals) local.enabled = false;
            string directory = $"Builds/P14-EstuaryTuned/{SystemInfo.graphicsDeviceVendorID:x4}-{SystemInfo.graphicsDeviceType}";
            Directory.CreateDirectory(directory);
            var report = new StringBuilder("distance_m,x,z,depth_m,attenuated_rms_m,control_rms_m\n");
            var phases = new StringBuilder("station,attenuation,phase_s,height_m\n");
            const int stationCount = 25, phaseCount = 48;
            Vector2 previous = default;
            float distance = 0f, riverRatio = 0f, bayRms = 0f, bayRatio = 0f;
            Vector2Int pixel = default;
            const int slice = 0;
            for (int station = 0; station < stationCount; station++)
            {
                route.SetProgress((float)station / (stationCount - 1));
                Vector2 position = new Vector2(camera.transform.position.x, camera.transform.position.z);
                yield return Settle(4);

                var lod = ocean._lodTransform._renderData[slice].Current;
                var depths = ocean._lodDataSeaDepths.DataTexture;
                var origin = new Vector2(lod._posSnapped.x, lod._posSnapped.z) - Vector2.one * (depths.width * .5f * lod._texelWidth);
                var right = camera.transform.right;
                var crossSection = new Vector2(right.x, right.z);
                // The camera flies above river bends. Sample the nearest wet bed across its route.
                var candidates = Enumerable.Range(-24, 49)
                    .OrderBy(offset => Mathf.Abs(offset))
                    .Select(offset => Vector2Int.FloorToInt((position + offset * .5f * crossSection - origin) / lod._texelWidth)).ToArray();
                int left = candidates.Min(point => point.x), bottom = candidates.Min(point => point.y);
                int width = candidates.Max(point => point.x) - left + 1, height = candidates.Max(point => point.y) - bottom + 1;
                Assert.That(left, Is.GreaterThanOrEqualTo(0));
                Assert.That(bottom, Is.GreaterThanOrEqualTo(0));
                Assert.That(left + width, Is.LessThanOrEqualTo(depths.width));
                Assert.That(bottom + height, Is.LessThanOrEqualTo(depths.height));
                var strip = ReadEstuaryStrip(depths, slice, left, bottom, width, height);
                float depth = 0f;
                foreach (var candidate in candidates)
                {
                    var depthData = strip[(candidate.y - bottom) * width + candidate.x - left];
                    float candidateDepth = ocean.SeaLevel - depthData.x + depthData.y;
                    if (!float.IsFinite(candidateDepth) || candidateDepth < .15f) continue;
                    pixel = candidate;
                    depth = candidateDepth;
                    break;
                }
                Assert.That(depth, Is.GreaterThan(0f), $"No wet bed within 12 m of station {station}.");
                position = origin + ((Vector2)pixel + Vector2.one * .5f) * lod._texelWidth;
                if (station > 0) distance += Vector2.Distance(previous, position);
                previous = position;

                var meanSquares = new float[2];
                for (int state = 0; state < meanSquares.Length; state++)
                {
                    offshore._respectShallowWaterAttenuation = state == 0 ? shallowWeight : 0f;
                    for (int phase = 0; phase < phaseCount; phase++)
                    {
                        clock._time = 1f + phase * .25f;
                        yield return null;
                        Assert.That(ocean._lodTransform._renderData[slice].Current._posSnapped, Is.EqualTo(lod._posSnapped));
                        Assert.That(ocean._lodTransform._renderData[slice].Current._texelWidth, Is.EqualTo(lod._texelWidth));
                        float displacement = ReadEstuaryStrip(ocean._lodDataAnimWaves.DataTexture, slice, pixel.x, pixel.y, 1, 1)[0].y;
                        Assert.That(float.IsFinite(displacement), Is.True);
                        meanSquares[state] += displacement * displacement / phaseCount;
                        phases.AppendLine(FormattableString.Invariant($"{station},{state == 0},{clock._time:R},{displacement:R}"));
                    }
                }

                float filtered = Mathf.Sqrt(meanSquares[0]), control = Mathf.Sqrt(meanSquares[1]);
                report.AppendLine(FormattableString.Invariant($"{distance:R},{position.x:R},{position.y:R},{depth:R},{filtered:R},{control:R}"));
                if (station == 0) riverRatio = filtered / control;
                if (station == stationCount - 1)
                {
                    bayRms = filtered;
                    bayRatio = filtered / control;
                }
            }
            File.WriteAllText(directory + "/longitudinal.csv", report.ToString());
            File.WriteAllText(directory + "/phase-pairs.csv", phases.ToString());

            // Check whether excitation was present in the FFT texture before the combine pass.
            float tunedFft = OffshoreFftPeak(offshore);
            offshore._spectrum = AssetDatabase.LoadAssetAtPath<OceanWaveSpectrum>(
                "Assets/Crest/Crest-Examples/LakesAndRivers/Settings/LakesAndRivers_WaveSpectrum_LakeLarge.asset");
            offshore._windSpeed = 25f;
            offshore._respectShallowWaterAttenuation = shallowWeight;
            clock._time = 1f;
            yield return Settle(4);
            float prototypeFft = OffshoreFftPeak(offshore);
            float prototypeCombinedPeak = 0f;
            for (int phase = 0; phase < 8; phase++)
            {
                clock._time = 1f + phase * .25f;
                yield return null;
                float value = ReadEstuaryStrip(ocean._lodDataAnimWaves.DataTexture, slice, pixel.x, pixel.y, 1, 1)[0].y;
                Assert.That(float.IsFinite(value), Is.True);
                prototypeCombinedPeak = Mathf.Max(prototypeCombinedPeak, Mathf.Abs(value));
            }
            File.WriteAllText(directory + "/offshore.txt", FormattableString.Invariant(
                $"GPU={SystemInfo.graphicsDeviceName}; API={SystemInfo.graphicsDeviceType}; tuned_fft_peak_m={tunedFft:R}; prototype_fft_peak_m={prototypeFft:R}; prototype_combined_peak_m={prototypeCombinedPeak:R}; bay_rms_m={bayRms:R}; river_ratio={riverRatio:R}; bay_ratio={bayRatio:R}\n"));

            if (SystemInfo.graphicsDeviceVendorID == 0x8086)
            {
                offshore._spectrum = spectrum;
                offshore._windSpeed = wind;
                var stages = new StringBuilder("resolution,texture,format,peak\n");
                foreach (int size in new[] { 32, 64, 128, 256 })
                {
                    offshore._resolution = size;
                    clock._time = 3f;
                    yield return Settle(4);
                    AppendOffshoreFftStages(stages, offshore);
                }
                File.WriteAllText(directory + "/fft-stages.csv", stages.ToString());
            }

            Assert.That(tunedFft, Is.GreaterThan(.04f));
            Assert.That(bayRms, Is.GreaterThan(.04f), "Tuned offshore waves must reach the rendered displacement field.");
            Assert.That(riverRatio, Is.LessThan(.85f));
            Assert.That(bayRatio, Is.GreaterThan(.90f));
        }
        finally
        {
            offshore._spectrum = spectrum;
            offshore._windSpeed = wind;
            offshore._resolution = resolution;
            offshore._respectShallowWaterAttenuation = shallowWeight;
            foreach (var local in locals) local.enabled = true;
            ocean.PopTimeProvider(clock);
            Object.Destroy(clock.gameObject);
            Time.timeScale = _scale;
            OceanRenderer.EnableGraphicsInBatchMode = graphics;
        }
        yield return new ExitPlayMode();
    }

    static RenderTexture RenderedOffshoreFft(ShapeFFT offshore)
    {
        Assert.That(offshore._enableBakedCollision, Is.False);
        using var commands = new CommandBuffer();
        var texture = FFTCompute.GenerateDisplacements(commands, offshore._resolution, -1f, offshore.WindTurbulence,
            offshore.WindDirRadForFFT, offshore.WindSpeed, OceanRenderer.Instance.CurrentTime, offshore._spectrum, false);
        Assert.That(commands.sizeInBytes, Is.Zero, "The texture must come from the rendered frame's cached generator.");
        return texture;
    }

    static float OffshoreFftPeak(ShapeFFT offshore) => EstuaryTexturePeak(RenderedOffshoreFft(offshore), true);

    static float EstuaryTexturePeak(RenderTexture texture, bool heightOnly)
    {
        var request = AsyncGPUReadback.Request(texture, 0, TextureFormat.RGBAFloat);
        request.WaitForCompletion();
        Assert.That(request.hasError, Is.False);
        float peak = 0f;
        for (int layer = 0; layer < request.layerCount; layer++)
        {
            foreach (var pixel in request.GetData<Vector4>(layer))
            {
                if (!float.IsFinite(pixel.x) || !float.IsFinite(pixel.y)) Assert.Fail("Offshore FFT produced a non-finite sample.");
                float value = heightOnly ? Mathf.Abs(pixel.y) : Mathf.Max(Mathf.Abs(pixel.x), Mathf.Abs(pixel.y));
                peak = Mathf.Max(peak, value);
            }
        }
        return peak;
    }

    static void AppendOffshoreFftStages(StringBuilder output, ShapeFFT offshore)
    {
        const BindingFlags Fields = BindingFlags.NonPublic | BindingFlags.Instance;
        var type = typeof(FFTCompute);
        var buffers = type.GetField("_waveBuffers", Fields);
        var texture = RenderedOffshoreFft(offshore);
        var generators = (Dictionary<int, FFTCompute>)type.GetField("_generators", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
        var generator = generators.Values.Single(candidate => (RenderTexture)buffers.GetValue(candidate) == texture);
        foreach (string name in new[] { "_spectrumInit", "_spectrumHeight", "_tempFFT1", "_waveBuffers" })
        {
            var target = (RenderTexture)type.GetField(name, Fields).GetValue(generator);
            float peak = EstuaryTexturePeak(target, name == "_waveBuffers");
            output.AppendLine(FormattableString.Invariant($"{offshore._resolution},{name},{target.graphicsFormat},{peak:R}"));
        }
    }

    [UnityTest, Timeout(90000)]
    public IEnumerator PortEstuarySpectrumInitializationProbe()
    {
        _capture = Time.captureFramerate;
        _scale = Time.timeScale;
        bool graphics = OceanRenderer.EnableGraphicsInBatchMode;
        OceanRenderer.EnableGraphicsInBatchMode = true;
        EditorSceneManager.OpenScene("Assets/CrestPortDemos/River_Estuary.unity");
        var shapes = Object.FindObjectsByType<ShapeFFT>();
        var offshore = shapes.Single(shape => shape.name == "Waves");
        foreach (var shape in shapes) shape.enabled = false;
        yield return new EnterPlayMode();

        var ocean = OceanRenderer.Instance;
        Assert.That(offshore._resolution, Is.EqualTo(128));
        Assert.That(offshore._enableBakedCollision, Is.False);
        var generator = new FFTCompute(offshore._resolution, -1f, offshore.WindSpeed,
            offshore.WindTurbulence, offshore.WindDirRadForFFT, offshore._spectrum);
        const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(FFTCompute);
        void Invoke(string name, params object[] arguments) => type.GetMethod(name, Members).Invoke(generator, arguments);
        T Get<T>(string name) => (T)type.GetField(name, Members).GetValue(generator);

        string directory = $"Builds/P14-SpectrumInit/{SystemInfo.graphicsDeviceVendorID:x4}-{SystemInfo.graphicsDeviceType}";
        Directory.CreateDirectory(directory);
        var report = new StringBuilder("trial,step,input_peak,input_cpu_gpu_error,spectrum_peak,fft_peak\n");
        try
        {
            using var commands = new CommandBuffer();
            var inputField = type.GetField("_texSpectrumControls", Members);
            Assert.That(ocean.Gravity, Is.GreaterThan(0f));
            for (int trial = 0; trial < 4; trial++)
            {
                Invoke("InitializeTextures");
                // Match the authored first-frame upload and submit in one command buffer.
                Invoke("InitialiseSpectrumHandControls");
                Invoke("InitializeSpectrum", commands);
                Invoke("UpdateSpectrum", commands, 3f);
                Invoke("DispatchFFT", commands);
                Graphics.ExecuteCommandBuffer(commands);
                commands.Clear();

                var input = (Texture2D)inputField.GetValue(generator);
                var spectrum = Get<RenderTexture>("_spectrumInit");
                var waves = Get<RenderTexture>("_waveBuffers");
                for (int step = 0; step < 3; step++)
                {
                    if (step == 1)
                    {
                        Invoke("InitializeSpectrum", commands);
                        Graphics.ExecuteCommandBuffer(commands);
                        commands.Clear();
                    }
                    if (step > 0)
                    {
                        Invoke("UpdateSpectrum", commands, 3f);
                        Invoke("DispatchFFT", commands);
                        Graphics.ExecuteCommandBuffer(commands);
                        commands.Clear();
                    }
                    var read = AsyncGPUReadback.Request(input, 0, TextureFormat.RFloat);
                    read.WaitForCompletion();
                    Assert.That(read.hasError, Is.False);
                    var uploaded = read.GetData<float>().ToArray();
                    var cpu = input.GetPixelData<float>(0).ToArray();
                    float error = uploaded.Zip(cpu, (a, b) => Mathf.Abs(a - b)).Max();
                    float spectrumPeak = EstuaryTexturePeak(spectrum, false);
                    float wavePeak = EstuaryTexturePeak(waves, true);
                    report.AppendLine(FormattableString.Invariant(
                        $"{trial},{step},{uploaded.Max():R},{error:R},{spectrumPeak:R},{wavePeak:R}"));
                    File.WriteAllText(directory + "/initialization.csv", report.ToString());
                    Assert.That(uploaded.Max(), Is.GreaterThan(0f));
                    Assert.That(error, Is.LessThan(.000001f));
                    Assert.That(spectrumPeak, Is.EqualTo(.06788716f).Within(.00001f));
                    Assert.That(wavePeak, Is.EqualTo(.68603516f).Within(.001f));
                }
                generator.Release();
                Invoke("CleanUp");
                yield return null;
            }
        }
        finally
        {
            generator.Release();
            Invoke("CleanUp");
            OceanRenderer.EnableGraphicsInBatchMode = graphics;
        }
        yield return new ExitPlayMode();
    }
    [UnityTest,Timeout(240000)] public IEnumerator OriginalRiverHeightAndFlowInputsChangeAndRestore()
    {
        _capture=Time.captureFramerate;_scale=Time.timeScale;OceanRenderer.EnableGraphicsInBatchMode=true;EditorSceneManager.OpenScene("Assets/Crest/Crest-Examples/LakesAndRivers/Scenes/LakesAndRivers.unity");
        foreach(var shape in Object.FindObjectsByType<ShapeWaves>())shape.enabled=false;
        yield return new EnterPlayMode();Time.captureFramerate=60;Time.timeScale=1;_stem=$"Evidence/OriginalLakesRivers-{SystemInfo.graphicsDeviceType}";
        var ocean=OceanRenderer.Instance;var camera=Camera.main;Assert.That(ocean,Is.Not.Null);Assert.That(camera,Is.Not.Null);ocean.ViewCamera=camera;
        new GameObject("River query pacing").AddComponent<BoatProbesQueryFence>();for(int i=0;i<60;i++)yield return null;
        var heights=Object.FindObjectsByType<RegisterHeightInput>();
        var discoveredFlows=Object.FindObjectsByType<RegisterFlowInput>();
        // Replay the original draw order on re-enable. Equal sort keys can preserve the
        // registration order, which need not match FindObjectsByType enumeration.
        var flowRegistrar=RegisterLodDataInputBase.GetRegistrar(typeof(LodDataMgrFlow));
        var flows=flowRegistrar.Select(entry=>entry.Value).OfType<RegisterFlowInput>().ToArray();
        Assert.That(heights.Length,Is.GreaterThan(0));
        Assert.That(flows,Is.Not.Empty);
        Assert.That(flows,Is.EquivalentTo(discoveredFlows));
        var clock=new GameObject("River fixed ocean clock").AddComponent<TimeProviderCustom>();clock._overrideTime=clock._overrideDeltaTime=clock._paused=true;clock._time=1;clock._deltaTime=0;ocean.PushTimeProvider(clock);Time.timeScale=0;
        camera.GetUniversalAdditionalCameraData().requiresDepthTexture=true;camera.GetUniversalAdditionalCameraData().renderPostProcessing=false;camera.allowMSAA=false;camera.aspect=16f/9;
        for(int i=0;i<16;i++)yield return null;_position=camera.transform.position;_rotation=camera.transform.rotation;
        File.WriteAllText(_stem+".txt",$"Original LakesAndRivers source camera={_position}; Heights={heights.Length}; Flow={flows.Length}; Terrain={Object.FindObjectsByType<Terrain>().Length}; Bodies={Object.FindObjectsByType<WaterBody>().Length}; Clip={ocean.CreateClipSurfaceData}. Original input names="+string.Join(";",heights.Select(h=>h.name))+" / "+string.Join(";",flows.Select(f=>f.name))+". Other ShapeWaves off only in fixture; original terrain/depth retained. Ocean clock1/delta0 +Unity timeScale0, capture60Hz/query fence, depth on/postprocess/MSAA off.\n");
        _target=new RenderTexture(640,360,24,RenderTextureFormat.ARGB32);_target.Create();
        var previous=Capture(camera,"initial");
        Color32[] on=null;
        for(int attempt=0;attempt<5;attempt++)
        {
            yield return Settle();
            on=Capture(camera,"on");
            int changedSincePrevious=previous.Zip(on,(a,b)=>a.Equals(b)?0:1).Sum();
            File.AppendAllText(_stem+".txt",$"WarmupCapture={attempt}; UnchangedInputDifferentPixels={changedSincePrevious}\n");
            if(changedSincePrevious==0) break;
            previous=on;
            on=null;
        }
        Assert.That(on,Is.Not.Null,"The source view must settle with inputs unchanged before the exact restoration check.");
        var onW=Read(ocean._lodDataSeaDepths.DataTexture,true);var onF=Read(ocean._lodDataFlow.DataTexture);
        foreach(var h in heights)h.enabled=false;foreach(var f in flows)f.enabled=false;for(int i=0;i<16;i++)yield return null;
        var offW=Read(ocean._lodDataSeaDepths.DataTexture,true);var offF=Read(ocean._lodDataFlow.DataTexture);var off=Capture(camera,"off");
        foreach(var h in heights)h.enabled=true;foreach(var f in flows)f.enabled=true;for(int i=0;i<16;i++)yield return null;
        Assert.That(flowRegistrar.Select(entry=>entry.Value).OfType<RegisterFlowInput>(),Is.EqualTo(flows),
            "Flow restoration must compare matching draw order.");
        var reW=Read(ocean._lodDataSeaDepths.DataTexture,true);var reF=Read(ocean._lodDataFlow.DataTexture);var restored=Capture(camera,"restored");
        double heightDelta=onW.Zip(offW,(a,b)=>(double)Math.Abs(a.y-b.y)).Sum();double flowDelta=onF.Zip(offF,(a,b)=>(double)(Math.Abs(a.x-b.x)+Math.Abs(a.y-b.y))).Sum();float heightRestore=onW.Zip(reW,(a,b)=>Math.Abs(a.y-b.y)).Max();float flowRestore=onF.Zip(reF,(a,b)=>(a-b).magnitude).Max();int changed=on.Zip(off,(a,b)=>Math.Abs(a.r-b.r)+Math.Abs(a.g-b.g)+Math.Abs(a.b-b.b)>6?1:0).Sum();int restore=on.Zip(restored,(a,b)=>a.Equals(b)?0:1).Sum();
        File.AppendAllText(_stem+".txt",$"Samples={onW.Length}; HeightDelta={heightDelta:R}; FlowDelta={flowDelta:R}; HeightRestoreMax={heightRestore:R}; FlowRestoreMax={flowRestore:R}; ChangedPixels={changed}; RestorePixels={restore}\n");
        Assert.That(heightDelta,Is.GreaterThan(1));Assert.That(flowDelta,Is.GreaterThan(1));Assert.That(heightRestore,Is.LessThan(.002));Assert.That(flowRestore,Is.LessThan(.002));Assert.That(changed,Is.GreaterThan(200));Assert.That(restore,Is.Zero);ocean.PopTimeProvider(clock);
    }
    [UnityTest, Timeout(240000)]
    public IEnumerator RiverHeightFlowAndWavesComposeAtFixedPhases()
    {
        _capture = Time.captureFramerate;
        _scale = Time.timeScale;
        OceanRenderer.EnableGraphicsInBatchMode = true;
        EditorSceneManager.OpenScene("Assets/Crest/Crest-Examples/LakesAndRivers/Scenes/LakesAndRivers.unity");
        yield return new EnterPlayMode();

        Time.captureFramerate = 60;
        Time.timeScale = 1;
        _stem = $"Evidence/P13-RiverComposition-{SystemInfo.graphicsDeviceType}";
        var ocean = OceanRenderer.Instance;
        var camera = Camera.main;
        Assert.That(ocean, Is.Not.Null);
        Assert.That(camera, Is.Not.Null);
        ocean.ViewCamera = camera;
        new GameObject("River query pacing").AddComponent<BoatProbesQueryFence>();
        yield return Settle(60);

        var depthInputs = RegisterLodDataInputBase.GetRegistrar(typeof(LodDataMgrSeaFloorDepth));
        var flowInputs = RegisterLodDataInputBase.GetRegistrar(typeof(LodDataMgrFlow));
        var heights = depthInputs.Select(entry => entry.Value).OfType<RegisterHeightInput>().ToArray();
        var flows = flowInputs.Select(entry => entry.Value).OfType<RegisterFlowInput>().ToArray();
        Assert.That(heights, Is.Not.Empty);
        Assert.That(flows, Is.Not.Empty);

        var waves = Object.FindObjectsByType<ShapeWaves>().Where(shape => shape.isActiveAndEnabled).ToArray();
        Assert.That(waves, Is.Not.Empty, "The original scene must provide its authored waves.");

        var clock = new GameObject("River fixed phase").AddComponent<TimeProviderCustom>();
        clock._overrideTime = clock._overrideDeltaTime = clock._paused = true;
        clock._time = 1;
        ocean.PushTimeProvider(clock);
        Time.timeScale = 0;
        camera.GetUniversalAdditionalCameraData().requiresDepthTexture = true;
        camera.GetUniversalAdditionalCameraData().renderPostProcessing = false;
        camera.allowMSAA = false;
        camera.aspect = 16f / 9;
        yield return Settle();
        var overview = camera.transform.position;
        var riverView = FindRiverView(ocean);
        camera.transform.SetPositionAndRotation(riverView, Quaternion.Euler(90f, 0f, 0f));
        yield return Settle();
        _position = camera.transform.position;
        _rotation = camera.transform.rotation;
        _target = new RenderTexture(640, 360, 24, RenderTextureFormat.ARGB32);
        Assert.That(_target.Create(), Is.True);
        File.WriteAllText(_stem + ".txt",
            $"HeightInputs={heights.Length}; FlowInputs={flows.Length}; Waves={string.Join(", ", waves.Select(wave => wave.GetType().Name))}; Overview={overview}; RiverCamera={riverView}; LODScale={ocean.Scale}; WindsKph={string.Join(", ", waves.Select(wave => wave.WindSpeed * 3.6f))}; fixed phases 1s and 2s.\n");

        var (depth, flow, wave) = ReadRiverFields(ocean);
        var frame = Capture(camera, "Phase1");
        var tiles = ocean.Root.GetComponentsInChildren<OceanChunkRenderer>()
            .Select(tile => tile.GetComponent<Renderer>()).Where(renderer => renderer != null && !renderer.forceRenderingOff).ToArray();
        Color32[] withoutSurface;
        try
        {
            foreach (var tile in tiles) tile.forceRenderingOff = true;
            withoutSurface = Capture(camera, "SurfaceHidden");
        }
        finally
        {
            foreach (var tile in tiles) tile.forceRenderingOff = false;
        }
        int visibleWater = ChangedPixels(frame, withoutSurface);
        File.AppendAllText(_stem + ".txt", $"SurfacePixels={visibleWater}\n");
        Assert.That(visibleWater, Is.GreaterThan(200), "The selected river view must contain visible water.");
        int overlap = 0, heightAndFlow = 0;
        float concurrentWavePeak = 0;
        for (int i = 0; i < depth.Length; i++)
        {
            if (Mathf.Abs(depth[i].y) <= .02f || new Vector2(flow[i].x, flow[i].y).sqrMagnitude <= .0004f) continue;
            heightAndFlow++;
            concurrentWavePeak = Mathf.Max(concurrentWavePeak, Mathf.Abs(wave[i].y));
            if (Mathf.Abs(wave[i].y) > .02f) overlap++;
        }
        File.AppendAllText(_stem + ".txt", $"OverlappingTexels={overlap}; HeightAndFlow={heightAndFlow}; ConcurrentWavePeak={concurrentWavePeak:R}; HeightPeak={depth.Max(v => Mathf.Abs(v.y)):R}; FlowPeak={flow.Max(v => new Vector2(v.x, v.y).magnitude):R}; WavePeak={wave.Max(v => Mathf.Abs(v.y)):R}; TotalTexels={depth.Length}\n");
        Assert.That(overlap, Is.GreaterThan(0), "Flow, local level and wave height must coexist in the same cascade texels.");

        clock._time = 2;
        yield return Settle();
        var (_, _, phase2Wave) = ReadRiverFields(ocean);
        double temporalWaveDelta = Difference(wave, phase2Wave, WaveHeight);
        int phasePixels = ChangedPixels(frame, Capture(camera, "Phase2"));
        File.AppendAllText(_stem + ".txt", $"Phase2WaveDelta={temporalWaveDelta:R}; Phase2ChangedPixels={phasePixels}\n");
        Assert.That(temporalWaveDelta, Is.GreaterThan(1));
        Assert.That(phasePixels, Is.GreaterThan(200));

        clock._time = 1;
        foreach (var input in heights) input.enabled = false;
        yield return Settle();
        var (noDepth, flowWithoutHeight, waveWithoutHeight) = ReadRiverFields(ocean);
        CheckContribution("HeightOff", Difference(depth, noDepth, WaveHeight), flowWithoutHeight, waveWithoutHeight);
        foreach (var input in heights) input.enabled = true;
        foreach (var input in flows) input.enabled = false;
        yield return Settle();
        var (depthWithoutFlow, noFlow, waveWithoutFlow) = ReadRiverFields(ocean);
        CheckContribution("FlowOff", Difference(flow, noFlow, FlowVector), depthWithoutFlow, waveWithoutFlow);
        foreach (var input in flows) input.enabled = true;
        yield return Settle();
        Assert.That(depthInputs.Select(entry => entry.Value).OfType<RegisterHeightInput>(), Is.EqualTo(heights));
        Assert.That(flowInputs.Select(entry => entry.Value).OfType<RegisterFlowInput>(), Is.EqualTo(flows));

        var (restoredDepth, restoredFlow, restoredWave) = ReadRiverFields(ocean);
        float depthRestore = MaximumDifference(depth, restoredDepth, WaveHeight);
        float flowRestore = MaximumDifference(flow, restoredFlow, FlowVector);
        float waveRestore = MaximumDifference(wave, restoredWave, (a, b) => (a - b).magnitude);
        int restoredPixels = ChangedPixels(frame, Capture(camera, "RestoredPhase1"));
        File.AppendAllText(_stem + ".txt",
            $"RestoreDepthMax={depthRestore:R}; RestoreFlowMax={flowRestore:R}; RestoreWaveMax={waveRestore:R}; RestoreChangedPixels={restoredPixels}\n");
        Assert.That(depthRestore, Is.LessThan(.002f));
        Assert.That(flowRestore, Is.LessThan(.002f));
        Assert.That(waveRestore, Is.LessThan(.002f));
        Assert.That(restoredPixels, Is.Zero);

        void CheckContribution(string phase, double delta, Vector4[] remainingInput, Vector4[] remainingWaves)
        {
            float inputPeak = phase == "HeightOff"
                ? remainingInput.Max(value => new Vector2(value.x, value.y).magnitude)
                : remainingInput.Max(value => Mathf.Abs(value.y));
            float wavePeak = remainingWaves.Max(value => Mathf.Abs(value.y));
            File.AppendAllText(_stem + ".txt", $"{phase}; InputDelta={delta:R}; OtherInputPeak={inputPeak:R}; WavePeak={wavePeak:R}\n");
            Assert.That(delta, Is.GreaterThan(1), phase);
            Assert.That(inputPeak, Is.GreaterThan(.02f), phase);
            Assert.That(wavePeak, Is.GreaterThan(.02f), phase);
        }
    }

    static Vector3 FindRiverView(OceanRenderer ocean)
    {
        var depth = ocean._lodDataSeaDepths.DataTexture;
        var flow = ocean._lodDataFlow.DataTexture;
        Assert.That(flow.width, Is.EqualTo(depth.width));
        var levels = AsyncGPUReadback.Request(depth, 0, TextureFormat.RGBAFloat);
        var currents = AsyncGPUReadback.Request(flow, 0, TextureFormat.RGBAFloat);
        levels.WaitForCompletion();
        currents.WaitForCompletion();
        Assert.That(levels.hasError || currents.hasError, Is.False);
        for (int layer = 0; layer < levels.layerCount; layer++)
        {
            var offsets = levels.GetData<Vector4>(layer);
            var velocities = currents.GetData<Vector4>(layer);
            int sample = -1;
            float strongest = .25f;
            for (int i = 0; i < offsets.Length; i++)
            {
                var depthSample = offsets[i];
                float waterDepth = ocean.SeaLevel + depthSample.y - depthSample.x;
                if (!float.IsFinite(waterDepth) || waterDepth < .25f || Mathf.Abs(depthSample.y) < .1f) continue;
                float speed = new Vector2(velocities[i].x, velocities[i].y).sqrMagnitude;
                if (speed <= strongest) continue;
                strongest = speed;
                sample = i;
            }
            if (sample < 0) continue;

            var lod = ocean._lodTransform._renderData[layer].Current;
            var x = lod._posSnapped.x + (sample % depth.width + .5f - depth.width * .5f) * lod._texelWidth;
            var z = lod._posSnapped.z + (sample / depth.width + .5f - depth.height * .5f) * lod._texelWidth;
            return new Vector3(x, ocean.SeaLevel + offsets[sample].y + 8f, z);
        }
        Assert.Fail("The overview must contain a shared footprint for the authored height and flow.");
        return default;
    }

    (Vector4[] depth, Vector4[] flow, Vector4[] wave) ReadRiverFields(OceanRenderer ocean)
    {
        var depth = ocean._lodDataSeaDepths.DataTexture;
        var flow = ocean._lodDataFlow.DataTexture;
        var wave = ocean._lodDataAnimWaves.DataTexture;
        Assert.That(flow.width, Is.EqualTo(depth.width));
        Assert.That(wave.width, Is.EqualTo(depth.width));
        Assert.That(flow.height, Is.EqualTo(depth.height));
        Assert.That(wave.height, Is.EqualTo(depth.height));
        return (Read(depth, true), Read(flow), Read(wave));
    }

    static IEnumerator Settle(int frames = 16)
    {
        for (int frame = 0; frame < frames; frame++) yield return null;
    }

    static float WaveHeight(Vector4 a, Vector4 b) => Mathf.Abs(a.y - b.y);
    static float FlowVector(Vector4 a, Vector4 b) => new Vector2(a.x - b.x, a.y - b.y).magnitude;
    static double Difference(Vector4[] a, Vector4[] b, Func<Vector4, Vector4, float> measure)
        => a.Zip(b, (left, right) => (double)measure(left, right)).Sum();
    static float MaximumDifference(Vector4[] a, Vector4[] b, Func<Vector4, Vector4, float> measure)
        => a.Zip(b, measure).Max();
    static int ChangedPixels(Color32[] a, Color32[] b)
        => a.Zip(b, (left, right) => Mathf.Abs(left.r - right.r) + Mathf.Abs(left.g - right.g) + Mathf.Abs(left.b - right.b) > 6)
            .Count(changed => changed);

    [UnityTearDown] public IEnumerator Cleanup()
    {
        OceanRenderer.EnableGraphicsInBatchMode=false;if(Application.isPlaying)yield return new ExitPlayMode();EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);Time.captureFramerate=_capture;Time.timeScale=_scale;if(_target!=null){_target.Release();Object.DestroyImmediate(_target);}
    }
}

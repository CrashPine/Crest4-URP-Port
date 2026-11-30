// Crest 4 URP port. MIT; see LICENSE.Crest.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Crest;
using Crest.Examples;
using UnityEditor;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.TestTools;
using Object=UnityEngine.Object;
public class OriginalWakeSceneTests
{
    int _capture; float _scale; RenderTexture _target;

    struct WakeFootprint
    {
        public float Peak, Length, Width;
        public int ActiveSamples, ActiveStations;
        public bool WidthCapped;
    }

    [UnityTest, Timeout(180000)]
    public IEnumerator BoatWakeBaselineFollowsTurnAndMeasuresDecay()
        => MeasureBoatWake(1f, 1f, "baseline");

    [UnityTest, Timeout(180000)]
    public IEnumerator BoatWakeReducedWeightsFollowTurnAndMeasureDecay()
        => MeasureBoatWake(.75f, .60f, "reduced");

    [UnityTest, Timeout(180000)]
    public IEnumerator BoatWakeLocalSternFoamMaintainsTurnAndStopsEmission()
        => MeasureBoatWake(.75f, .60f, "stern-foam", sternFoam: true);

    IEnumerator MeasureBoatWake(float bowWeight, float sternWeight, string variant, bool sternFoam = false)
    {
        _capture = Time.captureFramerate;
        _scale = Time.timeScale;
        OceanRenderer.EnableGraphicsInBatchMode = true;
        EditorSceneManager.OpenScene("Assets/CrestPortDemos/Ocean_LargeWaves.unity");
        yield return new EnterPlayMode();
        Time.captureFramerate = 60;
        Time.timeScale = 1;
        var ocean = OceanRenderer.Instance;
        var boat = Object.FindObjectsByType<BoatProbes>().Single();
        var camera = Camera.main;
        camera.GetComponent<Crest.URP.LargeWaveCameraRoute>().enabled = false;
        camera.transform.SetPositionAndRotation(new Vector3(2, 40, 2), Quaternion.Euler(90, 0, 0));
        camera.orthographic = true;
        camera.orthographicSize = 25;
        camera.aspect = 16f / 9f;
        camera.allowMSAA = false;
        camera.GetUniversalAdditionalCameraData().renderPostProcessing = false;
        ocean.ViewCamera = camera;
        ocean.Viewpoint = camera.transform;
        foreach (var wave in Object.FindObjectsByType<ShapeWaves>()) wave.enabled = false;
        var oceanSettings = new SerializedObject(ocean);
        oceanSettings.FindProperty("_minScale").floatValue = 16f;
        oceanSettings.FindProperty("_maxScale").floatValue = 16f;
        oceanSettings.ApplyModifiedPropertiesWithoutUndo();
        var clock = ocean.gameObject.AddComponent<TimeProviderCustom>();
        clock._overrideTime = clock._overrideDeltaTime = true;
        clock._deltaTime = 1f / 60f;
        ocean.PushTimeProvider(clock);
        var foamSettings = Object.Instantiate(ocean._lodDataFoam.Settings);
        foamSettings._prewarm = false;
        foamSettings._shorelineFoamStrength = 0;
        ocean._simSettingsFoam = foamSettings;

        var inputs = boat.GetComponentsInChildren<SphereWaterInteraction>();
        Assert.That(inputs.Length, Is.EqualTo(2));
        var foamInput = boat.GetComponent<Crest.URP.BoatSternFoam>();
        Assert.That(foamInput, Is.Not.Null, "The large-waves boat must have its authored foam emitter.");
        foamInput.enabled = false;
        foreach (var input in inputs)
        {
            input.enabled = false;
            if (!sternFoam)
                input._weight = input.transform.localPosition.z > 0 ? 5f * bowWeight : 3f * sternWeight;
        }
        boat._playerControlled = false;
        boat._engineBias = boat._turnBias = 0;
        var body = boat.GetComponent<Rigidbody>();
        var start = new Vector3(-9, 1, -20);
        body.position = start;
        body.rotation = Quaternion.identity;
        var fence = new GameObject("Wake query pacing").AddComponent<BoatProbesQueryFence>();
        try
        {
            for (int frame = 0; frame < 180; frame++)
            {
                clock._time = frame / 60f;
                yield return null;
            }
            float hullY = body.position.y;
            Assert.That(float.IsFinite(hullY) && Mathf.Abs(hullY) < 2, Is.True);
            // Prescribe identical hull speed and heading while retaining the settled waterline.
            boat.enabled = false;
            body.interpolation = RigidbodyInterpolation.None;
            body.isKinematic = true;
            boat.transform.SetPositionAndRotation(new Vector3(start.x,hullY,start.z), Quaternion.identity);
            var path = new List<(Vector2 position, Vector2 tangent, float distance)>
                { (new Vector2(start.x,start.z), Vector2.up, 0f) };
            var texture = ocean._lodDataDynWaves.DataTexture;
            var foam = ocean._lodDataFoam.DataTexture;
            string prefix = $"Evidence/P14-BoatWake-{variant}-{SystemInfo.graphicsDeviceType}";
            File.WriteAllText(prefix + ".csv", "time_s,stage,x_m,z_m,speed_mps,heading_deg,wake_peak_m,wake_length_m,wake_width_m,wake_active_samples,wake_active_stations,wake_width_capped,foam_peak,foam_length_m,foam_width_m,foam_active_samples,foam_active_stations,foam_width_capped\n");
            File.WriteAllText(prefix + ".txt", FormattableString.Invariant(
                $"HullY={hullY:R}; FoamFade={foamSettings._foamFadeRate:R}; WaveFoamStrength={foamSettings._waveFoamStrength:R}; WaveFoamCoverage={foamSettings._waveFoamCoverage:R}\n"));
            var profiles = new System.Text.StringBuilder("time_s,bow_peak_m,stern_sections,stern_foam_sections,longest_stern_foam_gap_m,local_foam_active,local_strength\n");
            foreach (var input in inputs)
                File.AppendAllText(prefix + ".txt", FormattableString.Invariant($"{input.name}; radius={input._radius:R}; weight={input._weight:R}; local={input.transform.localPosition}\n"));

            float travelled = 0;
            var empty = Measure(0, 0, 0, "idle");
            Assert.That(empty.wake.ActiveSamples, Is.Zero);
            Assert.That(empty.foam.ActiveSamples, Is.Zero);
            foamInput.enabled = sternFoam;
            foreach (var input in inputs) input.enabled = true;
            var position = path[0].position;
            float heading = 0;
            WakeFootprint atStop = default, foamAtStop = default, straight = default, turn = default;
            float halfWake = float.NaN, halfPeak = float.NaN, halfFoam = float.NaN;
            int emittedFrames = 0, stoppedEmissions = 0;
            bool stopped = false;
            // The Editor test enumerator can resume later than the game update that moved the hull.
            fence.FrameCompleted = () =>
            {
                if (foamInput.CurrentStrength <= 0f) return;
                emittedFrames++;
                if (stopped) stoppedEmissions++;
            };
            for (int frame = 1; frame <= 1440; frame++)
            {
                float time = frame / 60f;
                stopped = time >= 13f;
                float speed = time < 2 ? time * 2 : time < 11 ? 4 : Mathf.Max(0, (13 - time) * 2);
                heading = Mathf.Clamp01((time - 7) / 4) * 90;
                float angle = heading * Mathf.Deg2Rad;
                var forward = new Vector2(Mathf.Sin(angle), Mathf.Cos(angle));
                position += forward * (speed / 60f);
                travelled += speed / 60f;
                if (travelled - path[path.Count-1].distance >= .5f)
                    path.Add((position, forward, travelled));
                boat.transform.SetPositionAndRotation(new Vector3(position.x,hullY,position.y), Quaternion.Euler(0,heading,0));
                Physics.SyncTransforms();
                clock._time = 3 + time;
                yield return null;

                if (frame % 30 != 0) continue;
                string stage = time <= 2 ? "accelerate" : time <= 7 ? "straight" : time <= 11 ? "turn" : time < 13 ? "brake" : "stopped";
                var data = Measure(time, speed, heading, stage);
                if (frame == 420) straight = data.wake;
                if (frame == 660)
                {
                    turn = data.wake;
                    if (sternFoam) Assert.That(data.foam.ActiveSamples, Is.GreaterThan(336),
                        "The local stern input should restore foam coverage through the turn.");
                }
                if (frame == 780) { atStop = data.wake; foamAtStop = data.foam; }
                if (frame > 780 && float.IsNaN(halfWake) && data.wake.ActiveSamples * 2 <= atStop.ActiveSamples)
                    halfWake = time - 13;
                if (frame > 780 && float.IsNaN(halfPeak) && data.wake.Peak * 2 <= atStop.Peak)
                    halfPeak = time - 13;
                if (frame > 780 && foamAtStop.ActiveSamples > 0 && float.IsNaN(halfFoam) && data.foam.ActiveSamples * 2 <= foamAtStop.ActiveSamples)
                    halfFoam = time - 13;
                if (frame == 420 || frame == 660 || frame == 780 || frame == 1440)
                    CaptureWake(camera, $"{prefix}-{frame:D4}");
                if (frame == 660)
                {
                    var pose = camera.transform.position;
                    var rotation = camera.transform.rotation;
                    var sun = RenderSettings.sun;
                    var sunRotation = sun.transform.rotation;
                    try
                    {
                        var centre = boat.transform.position - new Vector3(4, 0, 7);
                        camera.transform.SetPositionAndRotation(centre + new Vector3(8, 23, -12),
                            Quaternion.LookRotation(new Vector3(-8, -23, 12)));
                        sun.transform.rotation = Quaternion.Euler(55, 145, 0);
                        CaptureWake(camera, $"{prefix}-turn-oblique");
                    }
                    finally
                    {
                        sun.transform.rotation = sunRotation;
                        camera.transform.SetPositionAndRotation(pose, rotation);
                    }
                }
            }
            File.AppendAllText(prefix+".txt", FormattableString.Invariant(
                $"Distance={travelled:R}; FinalHeading={heading:R}; WakeAreaHalfSeconds={halfWake:R}; WakePeakHalfSeconds={halfPeak:R}; FoamAreaHalfSeconds={halfFoam:R}; StopWakeSamples={atStop.ActiveSamples}; StopFoamSamples={foamAtStop.ActiveSamples}; EmittedFrames={emittedFrames}; StoppedEmissions={stoppedEmissions}\n"));
            File.WriteAllText(prefix+"-profiles.csv", profiles.ToString());
            Assert.That(travelled, Is.EqualTo(44).Within(.05f));
            Assert.That(straight.ActiveStations, Is.GreaterThan(4));
            Assert.That(turn.ActiveStations, Is.GreaterThan(4));
            Assert.That(atStop.ActiveSamples, Is.GreaterThan(10));
            if (sternFoam)
            {
                Assert.That(emittedFrames, Is.InRange(775, 779));
                Assert.That(stoppedEmissions, Is.Zero);
            }

            (WakeFootprint wake, WakeFootprint foam) Measure(float time, float speed, float yaw, string stage)
            {
                var lod = ocean._lodTransform._renderData[0].Current;
                var bounds = new Vector2(lod._posSnapped.x,lod._posSnapped.z) - Vector2.one * (.5f*texture.width*lod._texelWidth);
                var waveRequest = AsyncGPUReadback.Request(texture, 0, 0, texture.width, 0, texture.height, 0, 1, TextureFormat.RGFloat);
                var foamRequest = AsyncGPUReadback.Request(foam, 0, 0, foam.width, 0, foam.height, 0, 1, TextureFormat.RFloat);
                waveRequest.WaitForCompletion();
                foamRequest.WaitForCompletion();
                Assert.That(waveRequest.hasError || foamRequest.hasError, Is.False);
                var height = waveRequest.GetData<Vector2>();
                var amount = foamRequest.GetData<float>();
                WakeFootprint waves = default, bubbles = default;
                int sternSections = 0, sternFoamSections = 0;
                float gapStart = float.NaN, largestGap = 0;
                for (int i = 0; i < path.Count; i++)
                {
                    var station = path[i];
                    float behind = travelled - station.distance;
                    if (time != 0 && behind < 2.5f) continue;
                    var right = new Vector2(station.tangent.y,-station.tangent.x);
                    int waveLeft = 37, waveRight = -37, foamLeft = 37, foamRight = -37;
                    bool foamInCorridor = false;
                    for (int cross = -36; cross <= 36; cross++)
                    {
                        var uv = (station.position + right * (.5f*cross) - bounds) / lod._texelWidth;
                        int px = Mathf.FloorToInt(uv.x), py = Mathf.FloorToInt(uv.y);
                        Assert.That(px >= 0 && py >= 0 && px < texture.width && py < texture.height, Is.True);
                        int index = py * texture.width + px;
                        float wave = Mathf.Abs(height[index].x), foamValue = amount[index];
                        Assert.That(float.IsFinite(wave) && float.IsFinite(foamValue), Is.True);
                        waves.Peak = Mathf.Max(waves.Peak,wave);
                        bubbles.Peak = Mathf.Max(bubbles.Peak,foamValue);
                        if (wave > .01f) { waves.ActiveSamples++; waveLeft = Mathf.Min(waveLeft,cross); waveRight = cross; }
                        if (foamValue > .02f)
                        {
                            bubbles.ActiveSamples++;
                            foamLeft = Mathf.Min(foamLeft,cross);
                            foamRight = cross;
                            foamInCorridor |= Mathf.Abs(cross) <= 4;
                        }
                    }
                    if (behind >= 7 && behind <= 17)
                    {
                        sternSections++;
                        if (foamInCorridor)
                        {
                            sternFoamSections++;
                            gapStart = float.NaN;
                        }
                        else
                        {
                            if (float.IsNaN(gapStart)) gapStart = station.distance;
                            largestGap = Mathf.Max(largestGap, station.distance - gapStart + .5f);
                        }
                    }
                    Update(ref waves, waveLeft, waveRight, behind);
                    Update(ref bubbles, foamLeft, foamRight, behind);
                }
                var point = boat.transform.position;
                float angle = yaw * Mathf.Deg2Rad;
                var forward = new Vector2(Mathf.Sin(angle), Mathf.Cos(angle));
                var lateral = new Vector2(forward.y, -forward.x);
                var bow = new Vector2(point.x, point.z) + forward * 7.5f;
                float bowPeak = 0;
                for (int cross = -6; cross <= 6; cross++)
                {
                    var uv = (bow + lateral * (.5f*cross) - bounds) / lod._texelWidth;
                    int x = Mathf.FloorToInt(uv.x), y = Mathf.FloorToInt(uv.y);
                    Assert.That(x >= 0 && y >= 0 && x < texture.width && y < texture.height, Is.True);
                    bowPeak = Mathf.Max(bowPeak, Mathf.Abs(height[y * texture.width + x].x));
                }
                bool emission = foamInput.CurrentStrength > 0f;
                profiles.AppendLine(FormattableString.Invariant(
                    $"{time:R},{bowPeak:R},{sternSections},{sternFoamSections},{largestGap:R},{emission},{foamInput.CurrentStrength:R}"));
                File.AppendAllText(prefix+".csv", FormattableString.Invariant(
                    $"{time:R},{stage},{point.x:R},{point.z:R},{speed:R},{yaw:R},{waves.Peak:R},{waves.Length:R},{waves.Width:R},{waves.ActiveSamples},{waves.ActiveStations},{waves.WidthCapped},{bubbles.Peak:R},{bubbles.Length:R},{bubbles.Width:R},{bubbles.ActiveSamples},{bubbles.ActiveStations},{bubbles.WidthCapped}\n"));
                return (waves,bubbles);
            }
        }
        finally
        {
            fence.FrameCompleted = null;
            ocean.PopTimeProvider(clock);
            Object.Destroy(foamSettings);
        }
        yield return new ExitPlayMode();

        static void Update(ref WakeFootprint field, int left, int right, float behind)
        {
            if (right < left) return;
            field.ActiveStations++;
            field.WidthCapped |= left == -36 || right == 36;
            field.Length = Mathf.Max(field.Length, behind);
            field.Width = Mathf.Max(field.Width, (right - left + 1) * .5f);
        }
    }


    void CaptureWake(Camera camera, string prefix)
    {
        if (_target == null) _target = new RenderTexture(640,360,24,RenderTextureFormat.ARGB32);
        var previous = RenderTexture.active;
        var pixels = new Texture2D(_target.width,_target.height,TextureFormat.RGB24,false);
        try
        {
            RenderPipeline.SubmitRenderRequest(camera,new UniversalRenderPipeline.SingleCameraRequest { destination = _target });
            RenderTexture.active = _target;
            pixels.ReadPixels(new Rect(0,0,_target.width,_target.height),0,0);
            pixels.Apply();
            File.WriteAllBytes(prefix+".png",pixels.EncodeToPNG());
        }
        finally
        {
            RenderTexture.active = previous;
            Object.Destroy(pixels);
        }
    }
    [UnityTest,Timeout(300000)]
    public IEnumerator OriginalWakeRigGeneratesNativeWavesWithSourceOffControl()
    {
        _capture=Time.captureFramerate;_scale=Time.timeScale;
        string report=$"Evidence/OriginalWakes-{SystemInfo.graphicsDeviceType}.txt";
        File.WriteAllText(report,"Original BoatWakes.unity. Independent PlayMode lifecycles off/on/off; actual SimpleMotion and five SphereWaterInteraction. Live native simulation, capture60Hz/query fence; not performance or exact API parity.\n");
        foreach(bool active in new[]{false,true,false})
        {
            OceanRenderer.EnableGraphicsInBatchMode=true;EditorSceneManager.OpenScene("Assets/Crest/Crest-Examples/BoatDev/Scenes/BoatWakes.unity");
            var sources=Object.FindObjectsByType<SphereWaterInteraction>();Assert.That(sources.Length,Is.EqualTo(8));Assert.That(sources.Count(x=>x.transform.parent.name=="WakeRig"),Is.EqualTo(5));File.AppendAllText(report,"Sources="+string.Join(";",sources.Select(x=>x.name+":"+x._radius+":"+x._weight))+"\n");
            foreach(var source in sources)source.enabled=active;
            yield return new EnterPlayMode();Time.captureFramerate=60;Time.timeScale=1;
            var ocean=OceanRenderer.Instance;Assert.That(ocean,Is.Not.Null);Assert.That(ocean._lodDataDynWaves,Is.Not.Null);
            new GameObject("Wake test GPU query pacing").AddComponent<BoatProbesQueryFence>();
            var rig=Object.FindObjectsByType<SimpleMotion>().Single(x=>x.name=="WakeRig");var start=rig.transform.position;
            var camera=Camera.main;Assert.That(camera,Is.Not.Null);ocean.ViewCamera=camera;
            camera.GetUniversalAdditionalCameraData().requiresDepthTexture=true;camera.GetUniversalAdditionalCameraData().renderPostProcessing=false;camera.allowMSAA=false;camera.aspect=16f/9;
            for(int i=0;i<120;i++)yield return null;
            float distance=Vector3.Distance(start,rig.transform.position);Assert.That(distance,Is.GreaterThan(10));
            var request=AsyncGPUReadback.Request(ocean._lodDataDynWaves.DataTexture,0,TextureFormat.RGFloat);request.WaitForCompletion();Assert.That(request.hasError,Is.False);
            double energy=0;int nonzero=0;
            for(int layer=0;layer<request.layerCount;layer++)
            {
                double sum=0;int count=0;
                foreach(var value in request.GetData<Vector2>(layer)){Assert.That(float.IsFinite(value.x)&&float.IsFinite(value.y),Is.True);sum+=System.Math.Abs(value.x)+System.Math.Abs(value.y);if(value.sqrMagnitude>1e-12f)count++;}
                energy+=sum;nonzero+=count;File.AppendAllText(report,$"Enabled={active}; Layer={layer}; AbsSum={sum:R}; Nonzero={count}\n");
            }
            File.AppendAllText(report,$"Enabled={active}; Distance={distance:R}; Layers={request.layerCount}; AbsSum={energy:R}; Nonzero={nonzero}\n");
            Assert.That(request.layerCount,Is.EqualTo(7));
            if(active){Assert.That(energy,Is.GreaterThan(.001));Assert.That(nonzero,Is.GreaterThan(100));}
            else Assert.That(energy,Is.LessThan(1e-8),"No dynamic wave output without the original sphere inputs");
            _target=new RenderTexture(640,360,24,RenderTextureFormat.ARGB32);_target.Create();
            RenderPipeline.SubmitRenderRequest(camera,new UniversalRenderPipeline.SingleCameraRequest{destination=_target});
            var previous=RenderTexture.active;var cpu=new Texture2D(640,360,TextureFormat.RGBA32,false);
            try{RenderTexture.active=_target;cpu.ReadPixels(new Rect(0,0,640,360),0,0);cpu.Apply();int pink=cpu.GetPixels32().Count(c=>c.r>245&&c.g<10&&c.b>245);File.WriteAllBytes($"Evidence/OriginalWakes-{active}-{SystemInfo.graphicsDeviceType}.png",cpu.EncodeToPNG());File.AppendAllText(report,$"Pink={pink}\n");Assert.That(pink,Is.Zero);}
            finally{RenderTexture.active=previous;Object.DestroyImmediate(cpu);_target.Release();Object.DestroyImmediate(_target);_target=null;}
            yield return new ExitPlayMode();
        }
    }
    [UnityTest,Timeout(180000)]
    public IEnumerator SourceCameraGeometryVisibilityAndRestoration()
    {
        _capture=Time.captureFramerate;_scale=Time.timeScale;
        for(int cycle=0;cycle<3;cycle++)
        {
        OceanRenderer.EnableGraphicsInBatchMode=true;
        EditorSceneManager.OpenScene("Assets/Crest/Crest-Examples/BoatDev/Scenes/BoatWakes.unity");
        foreach(var source in Object.FindObjectsByType<SphereWaterInteraction>())source.enabled=cycle==1;
        yield return new EnterPlayMode();Time.captureFramerate=60;Time.timeScale=1;
        var camera=Camera.main;var ocean=OceanRenderer.Instance;ocean.ViewCamera=camera;
        new GameObject("Visibility query pacing").AddComponent<BoatProbesQueryFence>();
        string stem=$"Evidence/OriginalWakes-Visibility-toggle-cycle{cycle}-{SystemInfo.graphicsDeviceType}";
        File.WriteAllText(stem+".txt",$"StartCamera={camera.transform.position}; Rotation={camera.transform.eulerAngles}; Components="+string.Join(";",camera.GetComponents<MonoBehaviour>().Select(c=>c.GetType().Name))+"\n");
        camera.GetUniversalAdditionalCameraData().requiresDepthTexture=true;camera.GetUniversalAdditionalCameraData().renderPostProcessing=false;camera.allowMSAA=false;camera.aspect=16f/9;
        for(int i=0;i<120;i++)yield return null;
        var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        var renderers=scene.GetRootGameObjects().SelectMany(r=>r.GetComponentsInChildren<Renderer>()).Where(r=>r.GetComponentInParent<OceanRenderer>()==null).ToArray();
        var planes=GeometryUtility.CalculateFrustumPlanes(camera);
        File.AppendAllText(stem+".txt",$"EndCamera={camera.transform.position}; Rotation={camera.transform.eulerAngles}; Mask={camera.cullingMask}; Near={camera.nearClipPlane}; Far={camera.farClipPlane}\n");
        foreach(var r in renderers)File.AppendAllText(stem+".txt",$"Renderer={r.name}; Enabled={r.enabled}; ForceOff={r.forceRenderingOff}; Layer={r.gameObject.layer}; Bounds={r.bounds}; InFrustum={GeometryUtility.TestPlanesAABB(planes,r.bounds)}\n");
        _target=new RenderTexture(640,360,24,RenderTextureFormat.ARGB32);_target.Create();
        Color32[] Capture(string state)
        {
            RenderPipeline.SubmitRenderRequest(camera,new UniversalRenderPipeline.SingleCameraRequest{destination=_target});
            var old=RenderTexture.active;var cpu=new Texture2D(640,360,TextureFormat.RGBA32,false);
            try{RenderTexture.active=_target;cpu.ReadPixels(new Rect(0,0,640,360),0,0);cpu.Apply();var pixels=cpu.GetPixels32();File.WriteAllBytes(stem+"-"+state+".png",cpu.EncodeToPNG());Assert.That(pixels.Count(c=>c.r>245&&c.g<10&&c.b>245),Is.Zero);return pixels;}
            finally{RenderTexture.active=old;Object.DestroyImmediate(cpu);}
        }
        var on=Capture("on");var states=renderers.Select(r=>r.forceRenderingOff).ToArray();Color32[] off;
        try{foreach(var r in renderers)r.forceRenderingOff=true;off=Capture("off");}
        finally{for(int i=0;i<renderers.Length;i++)renderers[i].forceRenderingOff=states[i];}
        var restored=Capture("restored");int changed=on.Zip(off,(a,b)=>System.Math.Abs(a.r-b.r)+System.Math.Abs(a.g-b.g)+System.Math.Abs(a.b-b.b)>6?1:0).Sum();int restore=on.Zip(restored,(a,b)=>a.Equals(b)?0:1).Sum();
        File.AppendAllText(stem+".txt",$"GeometryChanged={changed}; RestoreChanged={restore}\n");Assert.That(changed,Is.GreaterThan(200));Assert.That(restore,Is.Zero);
        _target.Release();Object.DestroyImmediate(_target);_target=null;yield return new ExitPlayMode();
        }
    }
    [UnityTest,Timeout(300000)]
    public IEnumerator OriginalWakeSourcesContributeIndependently()
    {
        _capture=Time.captureFramerate;_scale=Time.timeScale;
        string report=$"Evidence/OriginalWakes-Isolation-{SystemInfo.graphicsDeviceType}.txt";
        File.WriteAllText(report,"Original saved sources, native radii/weights/positions; independent PlayMode lifecycles,120 frames, capture60Hz/query fence. All7 native RG channels finite. No image/performance/linear superposition law claim.\n");
        foreach(string mode in new[]{"rig","boat","Wake0.5m","Wake1m","Wake2.5m","Wake5m","Wake10m","rig-weight-zero"})
        {
            OceanRenderer.EnableGraphicsInBatchMode=true;EditorSceneManager.OpenScene("Assets/Crest/Crest-Examples/BoatDev/Scenes/BoatWakes.unity");
            var inputs=Object.FindObjectsByType<SphereWaterInteraction>();Assert.That(inputs.Length,Is.EqualTo(8));
            int selected=0;
            foreach(var input in inputs)
            {
                bool rig=input.transform.parent.name=="WakeRig";
                bool use=mode=="boat"?!rig:(mode=="rig"||mode=="rig-weight-zero"?rig:input.name==mode);
                input.enabled=use;if(use){selected++;File.AppendAllText(report,$"Case={mode}; Input={input.name}; Radius={input._radius:R}; Weight={input._weight:R}\n");if(mode=="rig-weight-zero")input._weight=0;}
            }
            Assert.That(selected,Is.EqualTo(mode=="boat"?3:(mode=="rig"||mode=="rig-weight-zero"?5:1)));
            yield return new EnterPlayMode();Time.captureFramerate=60;Time.timeScale=1;
            var ocean=OceanRenderer.Instance;ocean.ViewCamera=Camera.main;Assert.That(ocean._lodDataDynWaves,Is.Not.Null);
            new GameObject("Isolation query pacing").AddComponent<BoatProbesQueryFence>();
            for(int frame=0;frame<120;frame++)yield return null;
            var read=AsyncGPUReadback.Request(ocean._lodDataDynWaves.DataTexture,0,TextureFormat.RGFloat);read.WaitForCompletion();Assert.That(read.hasError,Is.False);Assert.That(read.layerCount,Is.EqualTo(7));
            double total=0;int cells=0;
            for(int layer=0;layer<read.layerCount;layer++)
            {
                double sum=0;int nonzero=0;
                foreach(var value in read.GetData<Vector2>(layer)){Assert.That(float.IsFinite(value.x)&&float.IsFinite(value.y),Is.True);sum+=System.Math.Abs(value.x)+System.Math.Abs(value.y);if(value.sqrMagnitude>1e-12f)nonzero++;}
                total+=sum;cells+=nonzero;File.AppendAllText(report,$"Case={mode}; Layer={layer}; AbsSum={sum:R}; Nonzero={nonzero}\n");
            }
            File.AppendAllText(report,$"Case={mode}; Total={total:R}; Nonzero={cells}\n");
            if(mode=="rig-weight-zero")Assert.That(total,Is.LessThan(1e-8));else{Assert.That(total,Is.GreaterThan(.001));Assert.That(cells,Is.GreaterThan(100));}
            yield return new ExitPlayMode();
        }
    }
    [UnityTearDown] public IEnumerator Cleanup()
    {
        OceanRenderer.EnableGraphicsInBatchMode=false;if(Application.isPlaying)yield return new ExitPlayMode();
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);Time.captureFramerate=_capture;Time.timeScale=_scale;
        if(_target!=null){_target.Release();Object.DestroyImmediate(_target);}
    }
}

// MIT. Development Player check for the authored large-waves boat.
#if DEVELOPMENT_BUILD
using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crest.URP
{
    public sealed partial class PortDemoController
    {
        IEnumerator CheckBoatWake()
        {
            Directory.CreateDirectory(_evidence);
            _results.Add($"Unity={Application.unityVersion}; API={SystemInfo.graphicsDeviceType}; GPU={SystemInfo.graphicsDeviceName}");
            var routine = RunBoatWake();
            while (true)
            {
                bool next;
                try { next = routine.MoveNext(); }
                catch (Exception exception)
                {
                    Debug.LogException(exception);
                    break;
                }
                if (!next) break;
                yield return routine.Current;
            }
            _results.Add($"Errors={_errors}");
            File.WriteAllLines(Path.Combine(_evidence, "boat-wake.txt"), _results);
            Application.Quit(_errors == 0 ? 0 : 1);
        }

        IEnumerator RunBoatWake()
        {
            const float dt = 1f / 60;
            const int stopFrame = 13 * 60;
            Time.captureFramerate = 60;
            var ocean = OceanRenderer.Instance;
            var boat = FindAnyObjectByType<BoatProbes>();
            var emitter = boat.GetComponent<BoatSternFoam>();
            var body = boat.GetComponent<Rigidbody>();
            var camera = Camera.main;
            bool captureSequence = Array.IndexOf(Environment.GetCommandLineArgs(), "-crestWakeVisual") >= 0;
            camera.GetComponent<LargeWaveCameraRoute>().enabled = false;
            var cameraPosition = captureSequence ? new Vector3(11, 32, -22) : new Vector3(2, 32, 2);
            var cameraRotation = captureSequence
                ? Quaternion.LookRotation(new Vector3(-3, 0, 1) - cameraPosition) : Quaternion.Euler(90, 0, 0);
            camera.transform.SetPositionAndRotation(cameraPosition, cameraRotation);
            camera.orthographic = true;
            camera.orthographicSize = 25;
            camera.aspect = 16f / 9;
            ocean.ViewCamera = camera;
            var viewpoint = new GameObject("Fixed wake simulation viewpoint");
            viewpoint.transform.position = new Vector3(2, 32, 2);
            ocean.Viewpoint = viewpoint.transform;
            if (captureSequence)
            {
                var referencePost = GameObject.Find("8 m reference post");
                if (referencePost != null) referencePost.SetActive(false);
                if (RenderSettings.sun != null) RenderSettings.sun.transform.rotation = Quaternion.Euler(55, 145, 0);
            }
            foreach (var shape in FindObjectsByType<ShapeWaves>(FindObjectsSortMode.None)) shape.enabled = false;
            // The diagnostic starts during scene bootstrap, before the foam manager's first update.
            var foamSettings = ocean._simSettingsFoam != null
                ? Instantiate(ocean._simSettingsFoam)
                : ScriptableObject.CreateInstance<SimSettingsFoam>();
            if (foamSettings._shorelineFoamStrength != 0f)
                throw new InvalidOperationException("The open-ocean scene must not generate shoreline foam from its depth cache.");
            foamSettings._prewarm = false;
            ocean._simSettingsFoam = foamSettings;
            var sources = boat.GetComponentsInChildren<SphereWaterInteraction>();
            if (sources.Length != 2 || emitter == null) throw new InvalidOperationException("Missing authored boat inputs.");
            foreach (var source in sources)
            {
                float expected = source.transform.localPosition.z > 0 ? 3.75f : 1.8f;
                if (Mathf.Abs(source._weight - expected) > .001f) throw new InvalidOperationException("Unexpected boat wave weight.");
                source.enabled = false;
            }
            boat._playerControlled = false;
            boat._engineBias = boat._turnBias = 0;
            body.position = new Vector3(-9, 1, -20);
            emitter.enabled = false;
            for (int i = 0; i < 180; i++) yield return null;
            int idleFoam = CountWakeFoam(ocean);
            _results.Add($"IdleFoamCells={idleFoam}");
            if (idleFoam > 0) throw new InvalidOperationException("Unexpected foam with a stationary hull and all wake sources off.");
            var position = body.position;
            position.x = -9;
            position.z = -20;
            boat.enabled = false;
            body.isKinematic = true;
            boat.transform.SetPositionAndRotation(position, Quaternion.identity);
            emitter.enabled = true;
            foreach (var source in sources) source.enabled = true;

            var tracePath = Path.Combine(_evidence, "boat-wake.csv");
            File.WriteAllText(tracePath, "time_s,speed_mps,heading_deg,x_m,z_m,foam_input,wave_peak_m,wave_active_cells,foam_active_cells\n");
            float stopPeak = 0, halfPeak = float.NaN;
            int stopped = 0, stoppedFoam = 0, stopWave = 0, stopFoam = 0;
            float halfWave = float.NaN, halfFoam = float.NaN;
            for (int frame = 1; frame <= 45 * 60; frame++)
            {
                float time = frame * dt;
                float speed = time < 2 ? time * 2 : time < 11 ? 4 : Mathf.Max(0, (13 - time) * 2);
                float yaw = Mathf.Clamp01((time - 7) / 4f) * 90;
                var rotation = Quaternion.Euler(0, yaw, 0);
                position += rotation * Vector3.forward * (speed * dt);
                boat.transform.SetPositionAndRotation(position, rotation);
                yield return null;

                if (frame >= stopFrame)
                {
                    stopped++;
                    if (emitter.CurrentStrength > 0) stoppedFoam++;
                }
                if (captureSequence && frame <= 1140 && frame % 6 == 0)
                    _pendingCapture = Path.Combine(_evidence, $"frame-{frame / 6 - 1:D4}.png");
                if (frame % 30 != 0) continue;
                var wake = ocean._lodDataDynWaves.DataTexture;
                var waveRead = AsyncGPUReadback.Request(wake, 0, 0, wake.width, 0, wake.height, 0, 1, TextureFormat.RGFloat);
                waveRead.WaitForCompletion();
                if (waveRead.hasError) throw new InvalidOperationException("Dynamic wave readback failed.");
                int waveCount = 0;
                float peak = 0;
                foreach (var value in waveRead.GetData<Vector2>())
                {
                    if (!float.IsFinite(value.x)) throw new InvalidOperationException("Non-finite wave.");
                    peak = Mathf.Max(peak, Mathf.Abs(value.x));
                    if (Mathf.Abs(value.x) > .01f) waveCount++;
                }
                int foamCount = CountWakeFoam(ocean);
                File.AppendAllText(tracePath, FormattableString.Invariant(
                    $"{time:R},{speed:R},{yaw:R},{position.x:R},{position.z:R},{emitter.CurrentStrength:R},{peak:R},{waveCount},{foamCount}\n"));
                if (frame == 660)
                {
                    if (waveCount < 100 || foamCount < 100 || Mathf.Abs(emitter.CurrentStrength - .15f) > .002f)
                        throw new InvalidOperationException("The turning boat did not produce its expected wake and foam.");
                    if (!captureSequence) _pendingCapture = Path.Combine(_evidence, "turn.png");
                }
                if (frame == stopFrame) { stopPeak = peak; stopWave = waveCount; stopFoam = foamCount; }
                if (frame > stopFrame)
                {
                    if (float.IsNaN(halfPeak) && peak * 2 <= stopPeak) halfPeak = time - 13;
                    if (float.IsNaN(halfWave) && waveCount * 2 <= stopWave) halfWave = time - 13;
                    if (float.IsNaN(halfFoam) && foamCount * 2 <= stopFoam) halfFoam = time - 13;
                }
            }
            _results.Add(FormattableString.Invariant(
                $"StopWaveCells={stopWave}; StopFoamCells={stopFoam}; StoppedFrames={stopped}; StoppedEmissionFrames={stoppedFoam}; WakePeakHalfSeconds={halfPeak:R}; WakeAreaHalfSeconds={halfWave:R}; FoamAreaHalfSeconds={halfFoam:R}"));
            Destroy(foamSettings);
            if (stoppedFoam != 0 || stopFoam <= 0 || stopWave <= 0 || !float.IsFinite(halfPeak) || !float.IsFinite(halfFoam))
                throw new InvalidOperationException("The stopped wake failed its emission or decay check.");
        }

        static int CountWakeFoam(OceanRenderer ocean)
        {
            var foam = ocean._lodDataFoam.DataTexture;
            var read = AsyncGPUReadback.Request(foam, 0, 0, foam.width, 0, foam.height, 0, 1, TextureFormat.RFloat);
            read.WaitForCompletion();
            if (read.hasError) throw new InvalidOperationException("Foam readback failed.");
            int count = 0;
            foreach (var value in read.GetData<float>())
            {
                if (!float.IsFinite(value)) throw new InvalidOperationException("Non-finite foam.");
                if (value > .02f) count++;
            }
            return count;
        }
    }
}
#endif

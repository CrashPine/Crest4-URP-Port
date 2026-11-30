// MIT. Sets up the port-owned river-to-open-water demonstration from LakesAndRivers.
using System;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Crest.URP.Editor
{
    public static class EstuarySceneSetup
    {
        const string Source = "Assets/Crest/Crest-Examples/LakesAndRivers/Scenes/LakesAndRivers.unity";
        public const string Destination = "Assets/CrestPortDemos/River_Estuary.unity";

        // Start at the surveyed river reach and follow the last spline knots past its mouth.
        static readonly Vector3[] Points =
        {
            new Vector3(26f, -21f, 301f),
            new Vector3(-3f, -24f, 305f),
            new Vector3(-34f, -25f, 313f),
            new Vector3(-63f, -24f, 321f),
            new Vector3(-100f, -22f, 332f),
        };

        public static void Create()
        {
            if (File.Exists(Destination)) throw new InvalidOperationException("Estuary scene already exists.");
            var scene = EditorSceneManager.OpenScene(Source);
            var camera = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Camera>())
                .Single(item => item.CompareTag("MainCamera"));
            var route = camera.gameObject.AddComponent<EstuaryCameraRoute>();
            var serialized = new SerializedObject(route);
            var points = serialized.FindProperty("_points");
            points.arraySize = Points.Length;
            for (int i = 0; i < Points.Length; i++) points.GetArrayElementAtIndex(i).vector3Value = Points[i];
            serialized.ApplyModifiedPropertiesWithoutUndo();
            route.SetProgress(0f);

            var terrains = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Terrain>()).ToArray();
            var report = new StringBuilder("section,x,z,terrain_y\n");
            for (int section = 0; section < Points.Length; section++)
            {
                var center = Points[section];
                for (int offset = -32; offset <= 32; offset += 2)
                {
                    var sample = center + new Vector3(.27f, 0f, .96f) * offset;
                    var terrain = terrains.FirstOrDefault(item =>
                    {
                        var local = sample - item.transform.position;
                        return local.x >= 0f && local.z >= 0f && local.x <= item.terrainData.size.x && local.z <= item.terrainData.size.z;
                    });
                    if (terrain == null) continue;
                    float y = terrain.SampleHeight(sample) + terrain.transform.position.y;
                    report.AppendLine(FormattableString.Invariant($"{section},{sample.x:R},{sample.z:R},{y:R}"));
                }
            }
            File.WriteAllText("Evidence/P14-Estuary-Terrain.csv", report.ToString());
            if (!EditorSceneManager.SaveScene(scene, Destination, saveAsCopy: true))
                throw new InvalidOperationException("Port-owned estuary scene save failed.");
        }

        public static void Tune()
        {
            var scene = EditorSceneManager.OpenScene(Destination);
            var roots = scene.GetRootGameObjects();
            var ocean = roots.SelectMany(root => root.GetComponentsInChildren<OceanRenderer>()).Single();
            var offshoreWaves = roots.SelectMany(root => root.GetComponentsInChildren<ShapeFFT>()).Single(shape => shape.name == "Waves");
            const string materialPath = "Assets/CrestPortDemos/River_Estuary.mat";
            const string foamPath = "Assets/CrestPortDemos/River_EstuaryFoam.asset";
            if (File.Exists(materialPath) || File.Exists(foamPath))
                throw new InvalidOperationException("Estuary tuning assets already exist.");

            var material = new Material(ocean.OceanMaterial);
            material.SetColor("_Diffuse", new Color(.035f, .115f, .145f));
            material.SetColor("_DiffuseGrazing", new Color(.035f, .115f, .145f));
            material.SetColor("_SubSurfaceShallowCol", new Color(.12f, .27f, .205f));
            material.SetColor("_DepthFogDensity", new Color(.24f, .17f, .12f));
            material.SetFloat("_SubSurfaceBase", .15f);
            material.SetFloat("_SubSurfaceDepthMax", 3f);
            material.SetFloat("_SubSurfaceDepthPower", 1.4f);
            material.SetFloat("_SubSurfaceShallowColour", 1f);
            material.EnableKeyword("_SUBSURFACESHALLOWCOLOUR_ON");
            material.SetFloat("_Roughness", .18f);
            AssetDatabase.CreateAsset(material, materialPath);
            var foam = UnityEngine.Object.Instantiate(ocean._simSettingsFoam);
            foam._shorelineFoamStrength = 1.4f;
            foam._shorelineFoamMaxDepth = .7f;
            AssetDatabase.CreateAsset(foam, foamPath);

            ocean.OceanMaterial = material;
            ocean._simSettingsFoam = foam;
            ocean._simSettingsAnimatedWaves = AssetDatabase.LoadAssetAtPath<SimSettingsAnimatedWaves>("Assets/CrestPortDemos/River_EstuaryAnimatedWaves.asset");
            offshoreWaves._spectrum = AssetDatabase.LoadAssetAtPath<OceanWaveSpectrum>("Assets/CrestPortDemos/River_EstuarySpectrum.asset");
            offshoreWaves._windSpeed = 48f;
            PrefabUtility.RecordPrefabInstancePropertyModifications(ocean);
            PrefabUtility.RecordPrefabInstancePropertyModifications(offshoreWaves);
            if (!EditorSceneManager.SaveScene(scene)) throw new InvalidOperationException("Estuary tuning save failed.");
        }
    }
}

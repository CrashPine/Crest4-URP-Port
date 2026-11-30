// MIT. Speed-controlled input for Crest's native foam simulation.
using UnityEngine;

namespace Crest.URP
{
    [DisallowMultipleComponent, RequireComponent(typeof(Rigidbody))]
    public sealed class BoatSternFoam : MonoBehaviour
    {
        [SerializeField] Shader _foamShader;
        [SerializeField] Vector3 _localCentre = new Vector3(0, 0, -8.9f);
        [SerializeField] Vector2 _size = new Vector2(5f, 6.2f);
        [SerializeField, Min(.01f)] float _fullSpeed = 4f;
        [SerializeField, Min(0f)] float _maxStrength = .15f;

        Rigidbody _body;
        RegisterFoamInput _input;
        Material _material;
        Mesh _mesh;
        Vector3 _lastPosition;
        bool _hasPosition;
        static readonly int Strength = Shader.PropertyToID("_Strength");
        public float CurrentStrength { get; private set; }

        void Awake()
        {
            _body = GetComponent<Rigidbody>();
            if (_foamShader == null) return;
            var patch = new GameObject("Stern foam input");
            patch.SetActive(false);
            patch.transform.SetParent(transform, false);
            patch.transform.localPosition = _localCentre;
            _mesh = BuildFoamFootprint();
            patch.AddComponent<MeshFilter>().sharedMesh = _mesh;
            _material = new Material(_foamShader);
            _material.SetFloat(Strength, 0);
            var renderer = patch.AddComponent<MeshRenderer>();
            renderer.enabled = false;
            renderer.sharedMaterial = _material;
            _input = patch.AddComponent<RegisterFoamInput>();
            _input.enabled = false;
            patch.SetActive(true);
        }

        Mesh BuildFoamFootprint()
        {
            const int across = 24, along = 28;
            int stride = across + 1;
            var vertices = new Vector3[stride * (along + 1)];
            var colours = new Color[vertices.Length];
            var triangles = new int[across * along * 6];
            int index = 0;
            for (int row = 0; row <= along; row++)
            {
                float distance = (float)row / along;
                // The turbulent centre spreads behind the transom. The weaker side ridges diverge from it.
                float width = Mathf.Lerp(.37f, 1f, distance);
                float envelope = Mathf.SmoothStep(0, 1, distance / .12f)
                    * (1f - Mathf.SmoothStep(0, 1, (distance - .32f) / .68f));
                float ridge = Mathf.Lerp(.31f, .68f, distance);
                for (int column = 0; column <= across; column++)
                {
                    int cell = row * stride + column;
                    float lateral = 2f * column / across - 1f;
                    float x = lateral * width;
                    vertices[cell] = new Vector3(x * _size.x * .5f, 0f, (.5f - distance) * _size.y);
                    float center = Mathf.Exp(-Mathf.Pow(lateral / .32f, 2));
                    float sides = Mathf.Exp(-Mathf.Pow((Mathf.Abs(lateral) - ridge) / .16f, 2));
                    float texture = Mathf.Lerp(.48f, 1f, Mathf.PerlinNoise(3.1f + x * 5f, 2.8f + distance * 11f));
                    float edge = 1f - Mathf.SmoothStep(0, 1, (Mathf.Abs(lateral) - .74f) / .26f);
                    colours[cell] = new Color(envelope * edge * texture * (.78f * center + .56f * sides), 0f, 0f, 1f);
                    if (column == across || row == along) continue;
                    triangles[index++] = cell;
                    triangles[index++] = cell + 1;
                    triangles[index++] = cell + stride;
                    triangles[index++] = cell + 1;
                    triangles[index++] = cell + stride + 1;
                    triangles[index++] = cell + stride;
                }
            }
            return new Mesh { name = "Tapered stern foam footprint", vertices = vertices, triangles = triangles, colors = colours };
        }

        void LateUpdate()
        {
            if (_input == null) return;
            var position = transform.position;
            var velocity = _body.linearVelocity;
            if (_body.isKinematic)
                velocity = _hasPosition && Time.deltaTime > 0 ? (position - _lastPosition) / Time.deltaTime : Vector3.zero;
            _lastPosition = position;
            _hasPosition = true;
            velocity.y = 0f;
            float speed = velocity.magnitude;
            ApplyStrength(speed > .01f ? _maxStrength * Mathf.Clamp01(speed / _fullSpeed) : 0f);
        }

        void ApplyStrength(float strength)
        {
            if (_input == null || strength == CurrentStrength) return;
            CurrentStrength = strength;
            _material.SetFloat(Strength, strength);
            _input.enabled = strength > 0f;
        }

        void OnDisable()
        {
            ApplyStrength(0f);
            _hasPosition = false;
        }

        void OnDestroy()
        {
            if (_input != null) Destroy(_input.gameObject);
            if (_material != null) Destroy(_material);
            if (_mesh != null) Destroy(_mesh);
        }
    }
}

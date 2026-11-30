// MIT. One downstream pass through the port's estuary scene.
using UnityEngine;

namespace Crest.URP
{
    [DisallowMultipleComponent, RequireComponent(typeof(Camera))]
    public sealed class EstuaryCameraRoute : MonoBehaviour
    {
        [SerializeField] Vector3[] _points;
        [SerializeField, Min(1f)] float _duration = 18f;
        float _started;

        public float Duration => _duration;

        void OnEnable()
        {
            _started = Time.time;
            SetProgress(0f);
        }

        void Update() => SetProgress((Time.time - _started) / _duration);

        public void SetProgress(float progress)
        {
            if (_points == null || _points.Length < 2) return;
            float cursor = Mathf.Clamp01(progress) * (_points.Length - 1);
            int segment = Mathf.Min(Mathf.FloorToInt(cursor), _points.Length - 2);
            float t = cursor - segment;
            Vector3 a = _points[segment], b = _points[segment + 1];
            Vector3 first = segment == 0 ? b - a : (b - _points[segment - 1]) * .5f;
            Vector3 last = segment + 2 == _points.Length ? b - a : (_points[segment + 2] - a) * .5f;
            Vector3 s = 2f * (a - b) + first + last;
            Vector3 q = 3f * (b - a) - 2f * first - last;
            Vector3 position = a + t * (first + t * (q + t * s));
            Vector3 tangent = first + t * (2f * q + 3f * t * s);
            Vector3 heading = new Vector3(tangent.x, 0f, tangent.z).normalized;
            transform.SetPositionAndRotation(position, Quaternion.LookRotation(heading + Vector3.down * .45f));
        }
    }
}

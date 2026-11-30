// MIT. Blends preconfigured wind-wave sources on the ocean's shared clock.
using UnityEngine;

namespace Crest.URP
{
    [DisallowMultipleComponent]
    public sealed class StormTransition : MonoBehaviour
    {
        public enum Weather { Calm, Storm, TurnedStorm }

        [SerializeField] ShapeFFT _calm;
        [SerializeField] ShapeFFT _storm;
        [SerializeField] ShapeFFT _turnedStorm;
        [SerializeField] Weather _initialWeather;
        [SerializeField, Min(0.1f)] float _settlingSeconds = 12f;

        Vector3 _authoredWeights;
        Vector3 _response;
        bool _ownsWeights;

        public Weather TargetWeather { get; private set; }
        public Vector3 WindWaveWeights { get; private set; }

        /// <summary>Changes the target without altering the current weights or their rates.</summary>
        public void TransitionTo(Weather weather)
        {
            if ((uint)weather > (uint)Weather.TurnedStorm)
                throw new System.ArgumentOutOfRangeException(nameof(weather));
            TargetWeather = weather;
        }

        void OnEnable()
        {
            if (!IsFixedSource(_calm) || !IsFixedSource(_storm) || !IsFixedSource(_turnedStorm)
                || _calm == _storm || _calm == _turnedStorm || _storm == _turnedStorm)
            {
                Debug.LogError("Storm transition requires three distinct active FFT inputs with assigned spectra and local wind overrides.", this);
                enabled = false;
                return;
            }

            _authoredWeights = new Vector3(_calm._weight, _storm._weight, _turnedStorm._weight);
            _ownsWeights = true;
            TargetWeather = _initialWeather;
            _response = TargetWeights();
            SetWeights(_response);
        }

        void Update()
        {
            var ocean = OceanRenderer.Instance;
            if (ocean == null) return;
            float delta = ocean.DeltaTime;
            if (delta <= 0f || !float.IsFinite(delta)) return;

            // Two cascaded first-order responses. Their exact solution uses only
            // nonnegative weights and preserves both displacement and its rate on retarget.
            // At the settling time a full step has reached more than 99% of its target.
            double step = 8.0 * delta / Mathf.Max(.1f, _settlingSeconds);
            double retention = System.Math.Exp(-step);
            double carry = step * retention;
            var target = TargetWeights();
            SetWeights(WindWaveWeights * (float)retention + _response * (float)carry
                + target * (float)System.Math.Max(0.0, 1.0 - retention - carry));
            _response = _response * (float)retention + target * (float)(1.0 - retention);
        }

        void OnDisable()
        {
            if (!_ownsWeights) return;
            _ownsWeights = false;
            if (_calm != null) _calm._weight = _authoredWeights.x;
            if (_storm != null) _storm._weight = _authoredWeights.y;
            if (_turnedStorm != null) _turnedStorm._weight = _authoredWeights.z;
        }

        Vector3 TargetWeights() => TargetWeather switch
        {
            Weather.Storm => Vector3.up,
            Weather.TurnedStorm => Vector3.forward,
            _ => Vector3.right,
        };

        void SetWeights(Vector3 weights)
        {
            WindWaveWeights = weights;
            _calm._weight = weights.x;
            _storm._weight = weights.y;
            _turnedStorm._weight = weights.z;
        }

        static bool IsFixedSource(ShapeFFT source) =>
            source != null && source.isActiveAndEnabled && source._spectrum != null
            && source._overrideGlobalWindSpeed && source._overrideGlobalWindDirection && source._overrideGlobalWindTurbulence;
    }
}

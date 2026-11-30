// MIT. Optional weather controls for Ocean_LargeWaves.
using UnityEngine;

namespace Crest.URP
{
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(100)]
    public sealed class LargeWavesWeatherDemo : MonoBehaviour
    {
        [SerializeField] ShapeFFT _steadyWaves;
        [SerializeField] StormTransition _weather;
        [SerializeField] ShapeFFT _swell;
        [SerializeField, Range(0f, 1f)] float _calmSwellWeight = .2f;
        [SerializeField, Range(0f, 1f)] float _stormSwellWeight = .8f;

        bool _restoreSteadyWaves;
        public StormTransition Weather => _weather;
        public bool DynamicWeather => _weather != null && _weather.isActiveAndEnabled;

        public void SetDynamicWeather(bool enabled)
        {
            if (!enabled)
            {
                if (_weather != null) _weather.gameObject.SetActive(false);
                if (_restoreSteadyWaves && _steadyWaves != null) _steadyWaves.enabled = true;
                _restoreSteadyWaves = false;
                return;
            }

            if (DynamicWeather || !isActiveAndEnabled || _weather == null || _steadyWaves == null) return;
            _weather.gameObject.SetActive(true);
            if (!DynamicWeather)
            {
                _weather.gameObject.SetActive(false);
                return;
            }

            _restoreSteadyWaves = _steadyWaves.enabled;
            _steadyWaves.enabled = false;
            UpdateSwell();
        }

        void OnDisable() => SetDynamicWeather(false);

        void LateUpdate()
        {
            if (DynamicWeather) UpdateSwell();
        }

        void UpdateSwell()
        {
            if (_swell == null) return;
            var weights = _weather.WindWaveWeights;
            // Both storms use the same swell energy and heading, including during retargeting.
            _swell._weight = Mathf.Lerp(_calmSwellWeight, _stormSwellWeight, weights.y + weights.z);
        }

        void OnGUI()
        {
            if (Application.isBatchMode) return;

            GUILayout.BeginArea(new Rect(Mathf.Max(15f, Screen.width - 335f), 15f, 320f, 95f), GUI.skin.box);
            if (DynamicWeather)
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Calm")) _weather.TransitionTo(StormTransition.Weather.Calm);
                if (GUILayout.Button("Storm")) _weather.TransitionTo(StormTransition.Weather.Storm);
                if (GUILayout.Button("Turned storm")) _weather.TransitionTo(StormTransition.Weather.TurnedStorm);
                GUILayout.EndHorizontal();
                GUILayout.Label($"Target: {_weather.TargetWeather}");
                if (GUILayout.Button("Return to fixed waves")) SetDynamicWeather(false);
            }
            else if (GUILayout.Button("Enable dynamic weather"))
            {
                SetDynamicWeather(true);
            }
            GUILayout.EndArea();
        }
    }
}

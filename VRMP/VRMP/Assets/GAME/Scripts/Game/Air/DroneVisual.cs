// DroneVisual.cs
// Makes the quadcopter look alive: spins every child named "Rotor*" and tilts the model into
// its direction of travel, the way a real quadcopter leans to fly.
//
// Only the MODEL tilts, never the root: the root carries the collider and the AirAgent's
// transform, and pitching those would tip the collider and fight the agent's own rotation.
// Rotors are found by name, set by the Blender script (VRMP/Tools/Blender/make_drone.py).

using System.Collections.Generic;
using UnityEngine;

namespace VRMP.Game
{
    public class DroneVisual : MonoBehaviour
    {
        [Tooltip("The child holding the imported model. Found by name 'Model' if empty.")]
        [SerializeField] private Transform _model;

        [Tooltip("Rotor speed, degrees per second.")]
        [SerializeField] private float _rotorSpeed = 2400f;

        [Tooltip("Degrees of lean per metre per second of horizontal speed.")]
        [SerializeField] private float _tiltPerSpeed = 9f;

        [SerializeField] private float _maxTilt = 20f;

        private readonly List<Transform> _rotors = new();
        private AirAgent _agent;
        private Quaternion _modelRest = Quaternion.identity;

        private void Awake()
        {
            _agent = GetComponent<AirAgent>();
            if (_model == null) _model = transform.Find("Model");
            if (_model != null) _modelRest = _model.localRotation;

            foreach (var t in GetComponentsInChildren<Transform>(true))
                if (t.name.StartsWith("Rotor")) _rotors.Add(t);

            if (_rotorSpeed == 0f) _rotorSpeed = 2400f;
            if (_maxTilt == 0f) _maxTilt = 20f;
        }

        private void LateUpdate()
        {
            float spin = _rotorSpeed * Time.deltaTime;

            // Around the MODEL's up in world space, not each rotor's local Y: the FBX axis
            // conversion may leave the rotors' local frames rotated, and the model's up is the
            // one axis that is right by construction.
            var axis = _model != null ? _model.up : transform.up;

            for (int i = 0; i < _rotors.Count; i++)
            {
                // Alternate directions, as on a real quad, so they do not read as one blur.
                float dir = (i & 1) == 0 ? 1f : -1f;
                _rotors[i].Rotate(axis, spin * dir, Space.World);
            }

            if (_model == null || _agent == null) return;

            // Lean into horizontal velocity, expressed in the drone's own frame.
            var v = transform.InverseTransformDirection(_agent.Velocity);
            float pitch = Mathf.Clamp(v.z * _tiltPerSpeed, -_maxTilt, _maxTilt);
            float roll = Mathf.Clamp(-v.x * _tiltPerSpeed, -_maxTilt, _maxTilt);

            var want = Quaternion.Euler(pitch, 0f, roll) * _modelRest;
            _model.localRotation = Quaternion.Slerp(_model.localRotation, want, 1f - Mathf.Exp(-6f * Time.deltaTime));
        }
    }
}

using System.Collections;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.XR;
using UnityEngine.XR.Management;

namespace InFlow
{
    /// <summary>OpenXR seated origin. Desktop preview remains available without an XR runtime.</summary>
    public sealed class InFlowXrRig : MonoBehaviour
    {
        Camera view;
        Transform origin;
        TrackedPoseDriver pose;
        InputAction position, rotation, tracking;
        Vector3 desktopPosition;
        Quaternion desktopRotation;
        bool centered;
        bool allowControllerRecenter;

        public void Configure(Camera camera, bool allowControllerRecenter = true)
        {
            this.allowControllerRecenter = allowControllerRecenter;
            view = camera;
            if (view == null) return;
            desktopPosition = view.transform.position;
            desktopRotation = view.transform.rotation;
            origin = new GameObject("Seated XR Origin").transform;
            origin.SetParent(transform, false);
            view.transform.SetParent(origin, true);
            pose = view.gameObject.AddComponent<TrackedPoseDriver>();
            position = new InputAction("Head position", InputActionType.Value, "<XRHMD>/centerEyePosition", expectedControlType: "Vector3");
            rotation = new InputAction("Head rotation", InputActionType.Value, "<XRHMD>/centerEyeRotation", expectedControlType: "Quaternion");
            tracking = new InputAction("Head tracking", InputActionType.Value, "<XRHMD>/trackingState", expectedControlType: "Integer");
            pose.positionInput = new InputActionProperty(position);
            pose.rotationInput = new InputActionProperty(rotation);
            pose.trackingStateInput = new InputActionProperty(tracking);
            pose.updateType = TrackedPoseDriver.UpdateType.UpdateAndBeforeRender;
            position.Enable(); rotation.Enable(); tracking.Enable();
            pose.enabled = XRSettings.isDeviceActive;
            StartCoroutine(InitializeXr());
        }

        IEnumerator InitializeXr()
        {
            // Player builds initialize OpenXR through XR Plug-in Management. In desktop
            // preview the absence of an OpenXR runtime must not prevent the scene running.
            for (int i = 0; i < 180 && !XRSettings.isDeviceActive; i++) yield return null;
            if (XRSettings.isDeviceActive)
            {
                pose.enabled = true;
                yield return null;
                Recenter();
            }
        }

        void Update()
        {
            if (pose == null) return;
            bool xr = XRSettings.isDeviceActive;
            pose.enabled = xr;
            if (xr && !centered && position.ReadValue<Vector3>().sqrMagnitude > .001f) Recenter();
            if (Keyboard.current != null && Keyboard.current.rKey.wasPressedThisFrame) Recenter();
            if (!allowControllerRecenter) return;
            UnityEngine.XR.InputDevice right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            if (right.TryGetFeatureValue(UnityEngine.XR.CommonUsages.secondaryButton, out bool recenter) && recenter && !recenterHeld) Recenter();
            recenterHeld = recenter;
        }
        bool recenterHeld;

        public void Recenter()
        {
            if (view == null || origin == null) return;
            if (XRSettings.isDeviceActive)
            {
                origin.rotation = Quaternion.Euler(0, desktopRotation.eulerAngles.y - view.transform.localEulerAngles.y, 0);
                origin.position = desktopPosition - origin.rotation * view.transform.localPosition;
                centered = true;
            }
            else
            {
                origin.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                view.transform.SetPositionAndRotation(desktopPosition, desktopRotation);
            }
        }

        void OnDestroy()
        {
            position?.Dispose(); rotation?.Dispose(); tracking?.Dispose();
        }
    }
}

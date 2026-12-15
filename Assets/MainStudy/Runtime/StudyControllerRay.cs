using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.XR;
using UnityEngine.InputSystem.XR.Haptics;
using UnityEngine.Rendering;
using UnityEngine.XR;

namespace InFlow.RouteStudy
{
    internal sealed class StudyControllerRay
    {
        internal const float ErrorAmplitude = 0.35f;
        internal const int ErrorDurationMs = 100;
        private const InputTrackingState PoseFields = InputTrackingState.Position | InputTrackingState.Rotation;
        private static readonly Color Idle = new Color(.33f, .84f, .72f, .54f);
        private static readonly Color Hover = new Color(.55f, 1f, .86f, 1f);
        private readonly string hand;
        private readonly Transform origin;
        private readonly LineRenderer beam;
        private bool triggerReady;
        private XRControllerWithRumble selectedController;
        private int selectionFrame;

        internal StudyControllerRay(string hand, Transform origin, Material material)
        {
            this.hand = hand;
            this.origin = origin;
            beam = new GameObject(hand + " selection ray", typeof(LineRenderer)).GetComponent<LineRenderer>();
            beam.transform.SetParent(origin, false);
            beam.sharedMaterial = material;
            beam.useWorldSpace = true;
            beam.positionCount = 2;
            beam.startWidth = .002f;
            beam.endWidth = .005f;
            beam.numCapVertices = 4;
            beam.shadowCastingMode = ShadowCastingMode.Off;
            beam.receiveShadows = false;
            Hide();
        }

        internal bool TryRead(out Ray ray, out bool select)
        {
            ray = default;
            select = false;
            var controller = InputSystem.GetDevice<XRController>(hand);
            var trigger = controller?.TryGetChildControl<ButtonControl>("triggerPressed");
            if (trigger == null || !TryReadPose(controller, out Pose pose))
            {
                Hide();
                return false;
            }

            ray = new Ray(origin.TransformPoint(pose.position), origin.TransformDirection(pose.rotation * Vector3.forward));
            bool pressed = trigger.isPressed;
            select = triggerReady && pressed;
            triggerReady = !pressed;
            selectedController = select ? controller as XRControllerWithRumble : null;
            if (select) selectionFrame = Time.frameCount;
            return true;
        }

        // Consume only the trigger edge that submitted this answer. A missing or
        // disconnected controller must never prevent the study from advancing.
        internal bool TryPulseError(out string handName)
        {
            handName = hand;
            var device = selectedController;
            selectedController = null;
            try
            {
                if (device == null || selectionFrame != Time.frameCount || !device.added || !device.enabled)
                    return false;
                // Same command as XRControllerWithRumble.SendImpulse, retaining its submission status.
                var impulse = SendHapticImpulseCommand.Create(0, ErrorAmplitude, ErrorDurationMs / 1000f);
                if (device.ExecuteCommand(ref impulse) >= 0) return true;
                // Some XR backends only expose impulses through the XR node of this hand.
                XRNode node = hand == "LeftHand" ? XRNode.LeftHand : XRNode.RightHand;
                var source = InputDevices.GetDeviceAtXRNode(node);
                return source.isValid && source.TryGetHapticCapabilities(out var caps) &&
                    caps.supportsImpulse && source.SendHapticImpulse(0, ErrorAmplitude, ErrorDurationMs / 1000f);
            }
            catch (System.Exception)
            {
                return false;
            }
        }

        private static bool TryReadPose(XRController controller, out Pose pose)
        {
            var aim = controller.TryGetChildControl("pointer");
            if (aim != null)
            {
                // Both OpenXR pose layouts expose these child controls.
                var tracked = aim.GetChildControl<ButtonControl>("isTracked");
                var state = aim.GetChildControl<IntegerControl>("trackingState");
                pose = new Pose(aim.GetChildControl<Vector3Control>("position").ReadValue(),
                    aim.GetChildControl<QuaternionControl>("rotation").ReadValue());
                return tracked.isPressed && ((InputTrackingState)state.ReadValue() & PoseFields) == PoseFields;
            }

            pose = new Pose(controller.devicePosition.ReadValue(), controller.deviceRotation.ReadValue());
            return controller.isTracked.isPressed && ((InputTrackingState)controller.trackingState.ReadValue() & PoseFields) == PoseFields;
        }

        internal void Show(Ray ray, StudyPanel.Hit hit)
        {
            Color tint = hit.Button == null ? Idle : Hover;
            beam.SetPosition(0, ray.origin);
            beam.SetPosition(1, hit.End - ray.direction * .002f);
            beam.startColor = beam.endColor = tint;
            beam.enabled = true;
        }

        internal void Hide()
        {
            triggerReady = false;
            selectedController = null;
            beam.enabled = false;
        }
    }
}

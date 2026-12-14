using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.XR;
using UnityEngine.Rendering;
using UnityEngine.XR;

namespace InFlow.RouteStudy
{
    internal sealed class StudyControllerRay
    {
        private const InputTrackingState PoseFields = InputTrackingState.Position | InputTrackingState.Rotation;
        private static readonly Color Idle = new Color(.33f, .84f, .72f, .54f);
        private static readonly Color Hover = new Color(.55f, 1f, .86f, 1f);
        private readonly string hand;
        private readonly Transform origin;
        private readonly LineRenderer beam;
        private bool triggerReady;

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
            return true;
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
            beam.enabled = false;
        }
    }
}

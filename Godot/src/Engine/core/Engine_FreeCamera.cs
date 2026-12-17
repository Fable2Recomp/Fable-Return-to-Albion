using System;
using Godot;

namespace Refii.Core;

public static partial class Engine_FreeCamera
{
    private static bool _devFreeCamActive;

    public static bool DevFreeCamActive
    {
        get => _devFreeCamActive;
        set
        {
            if (_devFreeCamActive == value)
            {
                return;
            }

            _devFreeCamActive = value;
            if (value)
            {
                DevController.MarkNeedsCapture();
            }
            else
            {
                DevController.Release();
            }
        }
    }

    public static Controller DevController { get; } = new("DevFreeCamInput", requireRightMouseButton: false);

    public static Transform3D Step(ref Vector3 position, ref float yaw, ref float pitch,
        Vector3 movement, Vector2 turn, Vector2 mouse, float seconds, float speed, float roll = 0)
    {
        seconds = float.IsFinite(seconds) ? Math.Clamp(seconds, 0, 0.05f) : 0;
        yaw -= turn.X * seconds * 1.8f + mouse.X * 0.0025f;
        pitch = Math.Clamp(pitch - turn.Y * seconds * 1.8f - mouse.Y * 0.0025f, -1.55f, 1.55f);
        Basis basis = Basis.FromEuler(new Vector3(pitch, yaw, roll));
        if (movement.LengthSquared() > 1) movement = movement.Normalized();
        position += (basis.X * movement.X + Vector3.Up * movement.Y + basis.Z * movement.Z) * speed * seconds;
        return new Transform3D(basis, position);
    }

    public static bool ShouldPauseInput(bool inputPaused, bool windowFocused) =>
        inputPaused || !windowFocused;

    public static Input.MouseModeEnum ResolveDesiredMouseMode(
        bool inputPaused,
        bool windowFocused,
        bool requireRightMouseButton,
        bool rightMouseButtonPressed)
    {
        if (ShouldPauseInput(inputPaused, windowFocused))
        {
            return Input.MouseModeEnum.Visible;
        }

        bool looking = !requireRightMouseButton || rightMouseButtonPressed;
        return looking ? Input.MouseModeEnum.Captured : Input.MouseModeEnum.Visible;
    }

    public sealed partial class MouseCaptureNode : Node
    {
        public Vector2 AccumulatedMotion;
        public bool RequireRightMouseButton { get; set; } = true;

        public override void _Notification(int what)
        {
            if (what == NotificationWMWindowFocusOut || what == NotificationApplicationFocusOut)
            {
                AccumulatedMotion = Vector2.Zero;
                if (DisplayServer.GetName() != "headless" && Input.MouseMode == Input.MouseModeEnum.Captured)
                {
                    Input.MouseMode = Input.MouseModeEnum.Visible;
                }
            }
            else if (what == NotificationWMWindowFocusIn || what == NotificationApplicationFocusIn)
            {
                AccumulatedMotion = Vector2.Zero;
            }
        }

        public override void _Input(InputEvent @event)
        {
            if (GetWindow() is { } ownerWindow && !ownerWindow.HasFocus())
            {
                return;
            }

            if (@event is InputEventMouseMotion mm &&
                (RequireRightMouseButton
                    ? Input.IsMouseButtonPressed(MouseButton.Right)
                    : Input.MouseMode == Input.MouseModeEnum.Captured))
            {
                AccumulatedMotion += mm.Relative;
            }
        }
    }

    public sealed class Controller
    {
        private readonly string _captureNodeName;
        private readonly bool _requireRightMouseButton;
        private MouseCaptureNode? _mouseCaptureNode;
        private Vector3 _position;
        private float _yaw;
        private float _pitch;
        private bool _needsCapture = true;

        public Controller(string captureNodeName, bool requireRightMouseButton = true)
        {
            _captureNodeName = captureNodeName;
            _requireRightMouseButton = requireRightMouseButton;
        }

        public bool RequireRightMouseButton => _requireRightMouseButton;
        public bool NeedsCapture => _needsCapture;
        public bool HasCaptured => !_needsCapture;
        public Vector3 Position => _position;

        public void MarkNeedsCapture() => _needsCapture = true;

        public void CaptureFrom(Transform3D startTransform)
        {
            _needsCapture = false;
            _position = startTransform.Origin;
            Vector3 euler = startTransform.Basis.GetEuler();
            _yaw = euler.Y;
            _pitch = Math.Clamp(euler.X, -1.55f, 1.55f);
        }

        public Transform3D StepFromKeyboardAndMouse(float delta, Node treeOwner, float baseSpeed = 18f, bool inputPaused = false)
        {
            if (_mouseCaptureNode is null || !GodotObject.IsInstanceValid(_mouseCaptureNode))
            {
                _mouseCaptureNode = new MouseCaptureNode
                {
                    Name = _captureNodeName,
                    RequireRightMouseButton = _requireRightMouseButton,
                };
                treeOwner.GetTree().Root.AddChild(_mouseCaptureNode);
            }

            bool headless = DisplayServer.GetName() == "headless";
            Window? ownerWindow = treeOwner.GetWindow();
            bool windowFocused = (ownerWindow is null || ownerWindow.HasFocus()) &&
                (headless || DisplayServer.WindowIsFocused());

            if (ShouldPauseInput(inputPaused, windowFocused))
            {
                _mouseCaptureNode.AccumulatedMotion = Vector2.Zero;
                if (!headless && Input.MouseMode != Input.MouseModeEnum.Visible)
                {
                    Input.MouseMode = Input.MouseModeEnum.Visible;
                }
                return new Transform3D(Basis.FromEuler(new Vector3(_pitch, _yaw, 0f)), _position);
            }

            Input.MouseModeEnum wanted = ResolveDesiredMouseMode(
                inputPaused,
                windowFocused,
                _requireRightMouseButton,
                Input.IsMouseButtonPressed(MouseButton.Right));
            if (!headless && Input.MouseMode != wanted)
            {
                Input.MouseMode = wanted;
            }

            float moveX = (Input.IsKeyPressed(Key.D) ? 1f : 0f) - (Input.IsKeyPressed(Key.A) ? 1f : 0f);
            float moveY = (Input.IsKeyPressed(Key.E) ? 1f : 0f) - (Input.IsKeyPressed(Key.Q) ? 1f : 0f);
            float moveZ = (Input.IsKeyPressed(Key.S) ? 1f : 0f) - (Input.IsKeyPressed(Key.W) ? 1f : 0f);
            float speed = baseSpeed * (Input.IsKeyPressed(Key.Shift) ? 3f : Input.IsKeyPressed(Key.Ctrl) ? 0.25f : 1f);
            Vector2 mouseDelta = _mouseCaptureNode.AccumulatedMotion;
            _mouseCaptureNode.AccumulatedMotion = Vector2.Zero;

            return Step(ref _position, ref _yaw, ref _pitch,
                new Vector3(moveX, moveY, moveZ), Vector2.Zero, mouseDelta, delta, speed);
        }

        public void Release(bool restoreVisibleMouse = true)
        {
            if (_mouseCaptureNode is not null && GodotObject.IsInstanceValid(_mouseCaptureNode))
            {
                _mouseCaptureNode.GetParent()?.RemoveChild(_mouseCaptureNode);
                _mouseCaptureNode.QueueFree();
            }

            _mouseCaptureNode = null;
            _needsCapture = true;
            if (restoreVisibleMouse && DisplayServer.GetName() != "headless")
            {
                Input.MouseMode = Input.MouseModeEnum.Visible;
            }
        }
    }
}

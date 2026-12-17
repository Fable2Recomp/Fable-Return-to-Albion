using System;
using System.Collections.Generic;
using Godot;
using Refii.Core;
using Refii.Hero;
using Refii.Host;
using Refii.Ui;

namespace Refii.Titles.Fable2;

using Refii.Game;

public partial class GameMorphMirror : Node
{
    private static GameMorphMirror? _current;
    private static Engine_MorphMirror? _actor;
    private Engine_MorphMirrorSettings? _settings;
    private Engine_MorphMirrorDogSettings? _dog;
    private bool _onDog;
    private float _focus;
    private Vector3 _previewDog;
    private float _dogPlace = Engine_MorphMirrorRuntime.DogOffset;
    private float _sentDogPlace;
    private float _sentDogRotation;
    private int _sentBreed;
    private double _breedWait;
    private CanvasLayer? _layer;
    private SubViewportContainer? _container;
    private Camera3D? _uiCamera;
    private Engine_UiMorphMirror? _ui;
    private Camera3D? _camera;
    private Transform3D _originalTransform;
    private float _originalFov;
    private float _originalHOffset;
    private Transform3D _previewTransform;
    private float _previewFov;
    private float _wideFov;
    private Vector3 _previewEye;
    private Vector3 _previewHero;
    private float _headHeight = 1.7f;
    private float _cameraZoom;
    private float _dogZoom;
    private float _mouseZoom;
    private double _headPoll;
    private Vector2 _size;
    private Vector2 _dragOrigin;
    private float _mouseTurn;
    private float _sentRotation;
    private uint _held = uint.MaxValue;
    private uint _generation;
    private double _poll;
    private double _touch;
    private double _repeat;
    private double _rotationPoll;
    private bool _dragging;
    private bool _closing;
    private bool _ignoreActive;
    /// <summary>The Mirror stands in player two's split view: their camera and their half, not the window's.</summary>
    private bool _second;
    private Vector2 _origin;
    /// <summary>The guest player at the Mirror, whose look it edits, and that player's joypad.</summary>
    private static int _player = 1;
    private static int _pad;

    public static bool OwnsInput => _current?._settings is not null;
    public static void Register(Engine_MorphMirror actor) => _actor = actor;
    public static void Unregister(Engine_MorphMirror actor)
    {
        if (_actor != actor) return;
        _current?.Close();
        _actor = null;
    }

    public static bool ObserveGuest(in HostBridge.GuestEntity entity)
    {
        if (entity.RecordHash != Engine_MorphMirrorRuntime.Record) return false;
        if (_actor is not null && IsInstanceValid(_actor)) _actor.Highlight(entity.Highlight);
        return true;
    }

    public static string? KeyLabel(string button) => button switch
    {
        "A" => "Enter", "B" => "Esc", "X" => "R", "DPad" => "Arrows", "LB" => "Q", "RB" => "E", _ => null
    };

    public const float FocusSeconds = 0.6f;

    public const double BreedRestSeconds = 0.45;

    public const float DogLookHeight = 0.65f, DogFaceHeight = 0.6f;

    public static readonly float[] DogPlaces = { -1.6f, 1.6f, -1.3f, 1.3f, -1.0f, 1.0f };

    public override void _Ready() => _current = this;

    public override void _Process(double delta)
    {
        if (_actor is null || !IsInstanceValid(_actor)) { if (OwnsInput) Close(); return; }
        if (!HostBridge.IsInGame) { if (OwnsInput) Close(); return; }
        _poll -= delta;
        if (_poll <= 0)
        {
            _poll = 0.1;
            uint generation = Fable2Bridge.GetNewGameState().Generation;
            if (_generation != generation)
            {
                if (OwnsInput) Close();
                _generation = generation;
            }
            bool active = HostBridge.TryGetModValue(Engine_MorphMirrorRuntime.ActiveKey, out float value) && value == 1;
            if (!active) _ignoreActive = false;
            if (!active && OwnsInput) Close();
            else if (active && !OwnsInput && !_ignoreActive)
            {
                if (CanOpen()) Open();
                else { Command("End"); _ignoreActive = true; }
            }
        }
        if (_settings is null) return;
        bool second = OnSecondView(_player, Engine_Views.Split);
        if (second != _second)
        {
            _second = second;
            if (second) GiveWindowCamera();
            else TakeWindowCamera();
            _size = Vector2.Zero;
        }
        _touch -= delta;
        if (_touch <= 0) { Command("Touch"); _touch = 1; }
        Resize();
        Engine_UiKeyGlyphs.Update();
        uint buttons = ReadButtons();
        uint pressed = buttons & ~_held;
        _held = buttons;
        if (_closing)
        {
            if (buttons == 0) Close();
            return;
        }
        if ((pressed & 1) != 0) RequestClose(true);
        else if ((pressed & 2) != 0) RequestClose(false);
        else if ((pressed & 4) != 0) ResetPage();
        else if ((pressed & 0x300) != 0) SwitchPage();
        uint navigation = buttons & 0xF0;
        _repeat -= delta;
        if ((pressed & 0xF0) != 0 || navigation != 0 && _repeat <= 0)
        {
            if ((navigation & 16) != 0) SelectRow(-1);
            if ((navigation & 32) != 0) SelectRow(1);
            if ((navigation & 64) != 0) Adjust(Page.Selected, -1);
            if ((navigation & 128) != 0) Adjust(Page.Selected, 1);
            _repeat = (pressed & 0xF0) != 0 ? 0.32 : 0.1;
            ShowPage();
        }
        SendBreed(delta, false);
        if (!_closing) UpdateView(delta);
    }

    private static bool CanOpen() => _actor?.Placement is { Enabled: true } && IsInstanceValid(_actor) &&
        // Not paused: the desktop's session, or no session at all on a host that steps its own guest (Android).
        GameSession.Current is not { Paused: true } && GameUi.WorldInteractionAllowed && !GamePhotoMode.Active &&
        // Any session: each player edits their own look where their hero is played (the Lua's player_here).
        !GameGoldenCock.OwnsInput && !Fable2Input.HostUiOwnsPad && !GameDevMenu.KeyboardCaptured &&
        GameGoldenCock.MenuAllowsInteraction(HostBridge.GetPauseState());

    private void Open()
    {
        try
        {
            // The game's UI stands beside the session on the desktop, beside this node on Android.
            var theme = (GameSession.Current?.GetParent() ?? GetParent())?.GetNodeOrNull<GameUi>("GameUi")?.PhotoModeTheme
                ?? throw new InvalidOperationException("The native mirror menu is unavailable.");
            // The player who used the Mirror (the Lua's RefiiMorphMirror.Update states it) edits their own look.
            int user = HostBridge.TryGetModValue(Engine_MorphMirrorRuntime.PlayerKey, out float stated) && stated is 1 or 2 ? (int)stated : 1;
            int slot = Math.Max(1, GameCharacterMorphs.SlotOfPlayer(user));
            _pad = slot == 2 ? GameInput.PadOfPlayer(2) : 0;
            int player = GameCharacterMorphs.PlayerOfSlot(slot) is var owner and not 0 ? owner : user;
            _player = player;
            _second = OnSecondView(player, Engine_Views.Split);
            if (!_second && !TakeWindowCamera()) throw new InvalidOperationException("The game camera is unavailable.");
            _settings = new Engine_MorphMirrorSettings(GameCharacterMorphs.StoredLookOf(player), GameUi.MoveCue,
                ModMorphRows(player), (morph, weight) => HostBridge.PostModCommand(
                    FormattableString.Invariant($"morph_set {player} {Engine_ModMorphs.Hex(morph.Id)} {weight:R}")));
            int breed = Engine_MorphMirrorDogSettings.BreedOf(
                HostBridge.TryGetModValue(Engine_MorphMirrorRuntime.DogBreedKey, out float statedBreed) ? statedBreed : float.NaN);
            _dog = new Engine_MorphMirrorDogSettings(breed, GameCharacterMorphs.StoredDogLookOf(player), GameUi.MoveCue);
            _sentBreed = _dog.OpenedBreed;
            _breedWait = 0;
            _onDog = false;
            _focus = 0;
            _sentDogRotation = 0;
            _sentDogPlace = 0;
            _held = uint.MaxValue;
            _closing = false;
            _touch = 0;
            _repeat = 0;
            _rotationPoll = 0;
            _sentRotation = 0;
            _mouseTurn = 0;
            _mouseZoom = 0;
            _cameraZoom = 0;
            _dogZoom = 0;
            _headHeight = 1.7f;
            _headPoll = 0;
            _layer = new CanvasLayer { Name = "MorphMirrorMenu", Layer = 121 };
            AddChild(_layer);
            _container = new SubViewportContainer { Stretch = true, MouseFilter = Control.MouseFilterEnum.Ignore };
            _layer.AddChild(_container);
            var viewport = new SubViewport { OwnWorld3D = true, TransparentBg = true, GuiDisableInput = true,
                RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
            _container.AddChild(viewport);
            _uiCamera = new Camera3D { Projection = Camera3D.ProjectionType.Orthogonal,
                Position = new Vector3(0, 0, 20000), Far = 40000, Current = true };
            viewport.AddChild(_uiCamera);
            _ui = new Engine_UiMorphMirror();
            viewport.AddChild(_ui);
            _ui.Build(theme);
            ShowPage();
            _size = Vector2.Zero;
            Resize();
            GameInput.ReleaseForPhotoMode();
            Input.MouseMode = Input.MouseModeEnum.Visible;
            if (_camera is not null) ApplyCamera(_camera);
        }
        catch (Exception exception)
        {
            Close();
            Command("End");
            GD.PushError("[morph-mirror] " + exception.Message);
        }
    }

    /// <summary>Each mod morph with <paramref name="player"/>'s weight now, as the hook answers it (the store, else the default).</summary>
    private static List<(ModMorph Morph, float Weight)> ModMorphRows(int player)
    {
        var rows = new List<(ModMorph, float)>();
        foreach (ModMorph morph in Engine_ModMorphs.All)
            rows.Add((morph, Engine_ModMorphs.Weight(morph, HostBridge.GetPlayerValue(player, morph.StoreKey))));
        return rows;
    }

    /// <summary>Places the window camera while the Mirror is up on the whole window (solo, shared screen, player one).</summary>
    public static bool ApplyCamera(Camera3D camera)
    {
        if (!OwnsInput || _current!._second) return false;
        camera.GlobalTransform = _current._previewTransform;
        camera.Fov = _current._previewFov;
        camera.HOffset = 0;
        return true;
    }

    /// <summary>Places player two's split-view camera while the Mirror is up in their half.</summary>
    public static bool ApplySecondCamera(Camera3D camera)
    {
        if (!OwnsInput || !_current!._second) return false;
        camera.GlobalTransform = _current._previewTransform;
        camera.KeepAspect = Camera3D.KeepAspectEnum.Height;
        camera.Fov = _current._previewFov;
        return true;
    }

    /// <summary>Whether <paramref name="player"/>'s Mirror stands in player two's split view: player two, while the screen is split.</summary>
    public static bool OnSecondView(int player, bool split) => player == 2 && split;

    private bool TakeWindowCamera()
    {
        _camera = GetViewport().GetCamera3D();
        if (_camera is null) return false;
        _originalTransform = _camera.GlobalTransform;
        _originalFov = _camera.Fov;
        _originalHOffset = _camera.HOffset;
        return true;
    }

    private void GiveWindowCamera()
    {
        if (_camera is not null && IsInstanceValid(_camera))
        {
            _camera.GlobalTransform = _originalTransform;
            _camera.Fov = _originalFov;
            _camera.HOffset = _originalHOffset;
        }
        _camera = null;
    }

    public static float ZoomFov(float fov, float zoom)
    {
        fov = float.IsFinite(fov) ? Math.Clamp(fov, 10, 120) : 60;
        zoom = float.IsFinite(zoom) ? Math.Clamp(zoom, 0, 1) : 0;
        return Mathf.Lerp(fov, Math.Min(20, fov), zoom);
    }

    public static Transform3D FrameCamera(Vector3 eye, Vector3 hero, float fov, float aspect,
        float panelFraction, float zoom = 0, float headHeight = 1.7f)
    {
        zoom = float.IsFinite(zoom) ? Math.Clamp(zoom, 0, 1) : 0;
        headHeight = float.IsFinite(headHeight) ? Math.Clamp(headHeight, 0.7f, 3.2f) : 1.7f;
        return FrameCameraAt(eye, hero + Vector3.Up * Mathf.Lerp(1.15f, headHeight, zoom), fov, aspect, panelFraction);
    }

    public static Transform3D FrameCameraAt(Vector3 eye, Vector3 target, float fov, float aspect, float panelFraction)
    {
        Basis basis = Basis.LookingAt(target - eye, Vector3.Up);
        float yaw = MathF.Atan(panelFraction * aspect * MathF.Tan(Mathf.DegToRad(fov * 0.5f)));
        return new Transform3D(basis * new Basis(Vector3.Up, yaw), eye);
    }

    private void Resize()
    {
        var seat = Engine_UiSeats.Of(GetViewport().GetVisibleRect().Size,
            _second ? Engine_UiSeats.Seat.PlayerTwo : Engine_UiSeats.Seat.Whole);
        Vector2 size = seat.Window;
        if (_size == size && _origin == seat.Origin || _container is null || _uiCamera is null || _ui is null) return;
        _size = size;
        _origin = seat.Origin;
        _container.Position = seat.Origin;
        _container.Size = size;
        float width = Math.Max(Engine_UiMorphMirror.Width + 40, 720 * size.X / Math.Max(1, size.Y));
        _uiCamera.KeepAspect = width == Engine_UiMorphMirror.Width + 40 ? Camera3D.KeepAspectEnum.Width : Camera3D.KeepAspectEnum.Height;
        _uiCamera.Size = _uiCamera.KeepAspect == Camera3D.KeepAspectEnum.Width ? width : 720;
        _ui.Layout(width);
        if (_actor?.Placement is { } placement && IsInstanceValid(_actor))
        {
            Transform3D world = _actor.GlobalTransform;
            _wideFov = placement.CameraFov;
            _previewEye = world * placement.CameraPosition;
            _previewHero = world * placement.HeroPose.Origin;
            Vector3 facing = world.Basis * -placement.HeroPose.Basis.Z;
            float aspect = size.X / Math.Max(1, size.Y);
            float panel = (Engine_UiMorphMirror.Width + 20) / width;
            _dogPlace = ChooseDogPlace(LevelTriangles(_previewEye, _previewHero), _previewEye, _previewHero, facing, _wideFov, aspect, panel);
            _previewDog = DogSpot(_previewHero, facing, _dogPlace);
            if (_dogPlace != _sentDogPlace)
            {
                _sentDogPlace = _dogPlace;
                HostBridge.PostModCommand(FormattableString.Invariant($"publish {Engine_MorphMirrorRuntime.DogPlaceKey} {_dogPlace:R}"));
            }
            Reframe();
        }
    }

    private void Reframe()
    {
        float aspect = _size.X / Math.Max(1, _size.Y);
        float width = Math.Max(Engine_UiMorphMirror.Width + 40, 720 * aspect);
        (_previewTransform, _previewFov) = FrameFocus(_previewEye, _previewHero, _previewDog, _wideFov, aspect,
            (Engine_UiMorphMirror.Width + 20) / width, _cameraZoom, _dogZoom, _headHeight, _focus);
    }

    public static Vector3 DogSpot(Vector3 hero, Vector3 facing, float offset = Engine_MorphMirrorRuntime.DogOffset)
    {
        var flat = new Vector3(facing.X, 0, facing.Z);
        if (!flat.IsFinite() || flat.LengthSquared() < 0.000001f || !float.IsFinite(offset)) return hero;
        return hero + (-flat.Normalized()).Cross(Vector3.Up) * offset;
    }

    public static Vector3 DogEye(Vector3 eye, Vector3 heroTarget, Vector3 dog) =>
        eye + (dog + Vector3.Up * DogLookHeight - heroTarget);

    public static (Transform3D Camera, float Fov) FrameFocus(Vector3 eye, Vector3 hero, Vector3 dog, float wideFov,
        float aspect, float panelFraction, float zoom, float headHeight, float focus) =>
        FrameFocus(eye, hero, dog, wideFov, aspect, panelFraction, zoom, zoom, headHeight, focus);

    public static (Transform3D Camera, float Fov) FrameFocus(Vector3 eye, Vector3 hero, Vector3 dog, float wideFov,
        float aspect, float panelFraction, float heroZoom, float dogZoom, float headHeight, float focus)
    {
        heroZoom = float.IsFinite(heroZoom) ? Math.Clamp(heroZoom, 0, 1) : 0;
        dogZoom = float.IsFinite(dogZoom) ? Math.Clamp(dogZoom, 0, 1) : 0;
        headHeight = float.IsFinite(headHeight) ? Math.Clamp(headHeight, 0.7f, 3.2f) : 1.7f;
        float t = float.IsFinite(focus) ? Math.Clamp(focus, 0, 1) : 0;
        t = t * t * (3 - 2 * t);
        float heroFov = ZoomFov(wideFov, heroZoom);
        Transform3D atHero = FrameCamera(eye, hero, heroFov, aspect, panelFraction, heroZoom, headHeight);
        if (t <= 0) return (atHero, heroFov);
        float dogFov = ZoomFov(wideFov, dogZoom);
        Vector3 dogEye = DogEye(eye, hero + Vector3.Up * 1.15f, dog);
        Vector3 dogTarget = dog + Vector3.Up * Mathf.Lerp(DogLookHeight, DogFaceHeight, dogZoom);
        Transform3D atDog = FrameCameraAt(dogEye, dogTarget, dogFov, aspect, panelFraction);
        if (t >= 1) return (atDog, dogFov);
        return (new Transform3D(atHero.Basis.Slerp(atDog.Basis, t), atHero.Origin.Lerp(atDog.Origin, t)), Mathf.Lerp(heroFov, dogFov, t));
    }

    public static float ChooseDogPlace(IReadOnlyList<Vector3> triangles, Vector3 eye, Vector3 hero, Vector3 facing,
        float fov, float aspect, float panelFraction)
    {
        float best = DogPlaces[0];
        int fewest = int.MaxValue;
        foreach (float place in DogPlaces)
        {
            int blocked = DogViewBlocks(triangles, eye, hero, DogSpot(hero, facing, place), fov, aspect, panelFraction);
            if (blocked == 0) return place;
            if (blocked < fewest) { fewest = blocked; best = place; }
        }
        return best;
    }

    public static int DogViewBlocks(IReadOnlyList<Vector3> triangles, Vector3 eye, Vector3 hero, Vector3 dog,
        float fov, float aspect, float panelFraction)
    {
        fov = float.IsFinite(fov) ? Math.Clamp(fov, 10, 120) : 60;
        aspect = float.IsFinite(aspect) && aspect > 0 ? aspect : 16f / 9f;
        Vector3 dogEye = DogEye(eye, hero + Vector3.Up * 1.15f, dog);
        Vector3 dogTarget = dog + Vector3.Up * DogLookHeight;
        Transform3D view = FrameCameraAt(dogEye, dogTarget, fov, aspect, panelFraction);
        var segments = new List<(Vector3 From, Vector3 To)>
        {
            (eye, dogEye),
            (hero + Vector3.Up * 0.9f + (dog - hero) * 0.3f, dog + Vector3.Up * 0.4f),
        };
        float depth = (dogTarget - dogEye).Dot(-view.Basis.Z) * 0.85f;
        float half = MathF.Tan(Mathf.DegToRad(fov * 0.5f));
        float left = -1 + 2 * Math.Clamp(panelFraction, 0, 0.9f);
        for (int i = 0; i < 5; i++)
        for (int j = 0; j < 4; j++)
        {
            float x = Mathf.Lerp(left, 1, i / 4f);
            float y = Mathf.Lerp(-0.9f, 0.9f, j / 3f);
            Vector3 ray = view.Basis * new Vector3(x * half * aspect, y * half, -1);
            segments.Add((dogEye, dogEye + ray * depth));
        }
        int blocked = 0;
        foreach (var (from, to) in segments)
            if (SegmentBlocked(triangles, from, to)) blocked++;
        return blocked;
    }

    public static bool SegmentBlocked(IReadOnlyList<Vector3> triangles, Vector3 from, Vector3 to)
    {
        for (int i = 0; i + 2 < triangles.Count; i += 3)
        {
            Vector3 a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
            Vector3 normal = (b - a).Cross(c - a);
            float length = normal.Length();
            if (length < 0.000001f || Math.Abs(normal.Y / length) > 0.8f) continue;
            if (SegmentHits(from, to, a, b, c)) return true;
        }
        return false;
    }

    public static bool SegmentHits(Vector3 from, Vector3 to, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 direction = to - from;
        Vector3 ab = b - a, ac = c - a;
        Vector3 p = direction.Cross(ac);
        float det = ab.Dot(p);
        if (Math.Abs(det) < 1e-9f) return false;
        float inverse = 1 / det;
        Vector3 s = from - a;
        float u = s.Dot(p) * inverse;
        if (u < 0 || u > 1) return false;
        Vector3 q = s.Cross(ab);
        float v = direction.Dot(q) * inverse;
        if (v < 0 || u + v > 1) return false;
        float t = ac.Dot(q) * inverse;
        return t >= 0 && t <= 1;
    }

    private List<Vector3> LevelTriangles(Vector3 eye, Vector3 hero)
    {
        var triangles = new List<Vector3>();
        if (_actor is null || !IsInstanceValid(_actor) || _actor.GetParent() is not Node root) return triangles;
        var region = new Aabb(eye, Vector3.Zero).Expand(hero).Grow(3.5f);
        Node? glass = _actor.GetNodeOrNull("MorphMirror");
        var pending = new Stack<Node>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            Node node = pending.Pop();
            if (node == glass || node is GameEntities) continue;
            if (node is MeshInstance3D { Mesh: { } mesh } instance && instance.IsVisibleInTree())
                AddTriangles(triangles, mesh, instance.GlobalTransform, region);
            else if (node is MultiMeshInstance3D { Multimesh: { Mesh: { } shared } multimesh } batch && batch.IsVisibleInTree())
            {
                Transform3D placed = batch.GlobalTransform;
                int count = multimesh.VisibleInstanceCount >= 0 ? Math.Min(multimesh.VisibleInstanceCount, multimesh.InstanceCount) : multimesh.InstanceCount;
                for (int i = 0; i < count; i++)
                    AddTriangles(triangles, shared, placed * multimesh.GetInstanceTransform(i), region);
            }
            foreach (Node child in node.GetChildren()) pending.Push(child);
        }
        return triangles;
    }

    private static void AddTriangles(List<Vector3> triangles, Mesh mesh, Transform3D world, Aabb region)
    {
        if (!(world * mesh.GetAabb()).Intersects(region)) return;
        Vector3[] faces = mesh.GetFaces();
        for (int i = 0; i + 2 < faces.Length; i += 3)
        {
            Vector3 a = world * faces[i], b = world * faces[i + 1], c = world * faces[i + 2];
            if (!new Aabb(a, Vector3.Zero).Expand(b).Expand(c).Intersects(region)) continue;
            triangles.Add(a);
            triangles.Add(b);
            triangles.Add(c);
        }
    }

    private void UpdateZoom(double delta)
    {
        float step = (float)Math.Clamp(delta, 0, 0.1);
        float next = Mathf.MoveToward(_cameraZoom, _settings!.Zoom, step * 2.5f);
        bool changed = next != _cameraZoom;
        _cameraZoom = next;
        float dogNext = Mathf.MoveToward(_dogZoom, _dog?.Zoom ?? 0, step * 2.5f);
        changed |= dogNext != _dogZoom;
        _dogZoom = dogNext;
        float focus = Mathf.MoveToward(_focus, _onDog ? 1 : 0, step / FocusSeconds);
        changed |= focus != _focus;
        _focus = focus;
        if (_cameraZoom > 0)
        {
            _headPoll -= delta;
            if (_headPoll <= 0)
            {
                _headPoll = 0.1;
                if (GameEntities.Current?.TryHeroHeadPosition(out Vector3 head, _player) == true)
                {
                    float height = Math.Clamp(head.Y - _previewHero.Y + 0.12f, 0.7f, 3.2f);
                    if (Math.Abs(height - _headHeight) > 0.01f)
                    {
                        _headHeight = height;
                        changed = true;
                    }
                }
            }
        }
        if (changed) Reframe();
    }

    private void Preview()
    {
        if (_settings is null) return;
        GameCharacterMorphs.Preview(_player, _settings.Look());
        ShowPage();
    }

    private void UpdateView(double delta)
    {
        if (!GameInput.PointerLive) { EndDrag(); _mouseZoom = 0; _touchTurn = 0; }
        int pad = GameInput.LiveJoypadForPad(_pad);
        float stick = pad >= 0 ? Input.GetJoyAxis(pad, JoyAxis.RightX) : 0;
        if (_onDog && _dog is not null) _dog.Rotate(stick, _mouseTurn + _touchTurn, (float)delta);
        else _settings!.Rotate(stick, _mouseTurn + _touchTurn, (float)delta);
        float zoomStick = pad >= 0 ? -Input.GetJoyAxis(pad, JoyAxis.RightY) : 0;
        if (_onDog && _dog is not null) _dog.ZoomBy(zoomStick, _mouseZoom, (float)delta);
        else _settings!.ZoomBy(zoomStick, _mouseZoom, (float)delta);
        _mouseTurn = 0;
        _touchTurn = 0;
        _mouseZoom = 0;
        UpdateZoom(delta);
        _rotationPoll -= delta;
        if (_rotationPoll > 0) return;
        if (_settings!.Rotation != _sentRotation)
        {
            _sentRotation = _settings.Rotation;
            _rotationPoll = 1.0 / 30;
            HostBridge.PostModCommand(FormattableString.Invariant($"publish {Engine_MorphMirrorRuntime.RotationKey} {_sentRotation:R}"));
        }
        if (_dog is not null && _dog.Rotation != _sentDogRotation)
        {
            _sentDogRotation = _dog.Rotation;
            _rotationPoll = 1.0 / 30;
            HostBridge.PostModCommand(FormattableString.Invariant($"publish {Engine_MorphMirrorRuntime.DogRotationKey} {_sentDogRotation:R}"));
        }
    }

    private IEngine_MorphMirrorPage Page => _onDog && _dog is { HasDog: true } dog ? dog : _settings!;

    private void ShowPage()
    {
        if (_ui is null || _settings is null) return;
        string? other = _dog is { HasDog: true }
            ? Refii.Text.Engine_OwnWords.Say(_onDog ? "REFII_F2_MIRROR_HERO" : "REFII_F2_MIRROR_DOG")
            : null;
        _ui.ShowSettings(Page, other);
    }

    private void SwitchPage()
    {
        if (_settings is null || _dog is not { HasDog: true }) return;
        _onDog = !_onDog;
        EndDrag();
        GameUi.MoveCue(_onDog ? 1 : -1);
        ShowPage();
    }

    private void SelectRow(int direction)
    {
        if (_onDog && _dog is { HasDog: true } dog) dog.Select(direction);
        else _settings?.Select(direction);
    }

    private void ResetPage()
    {
        if (_onDog && _dog is { HasDog: true } dog)
        {
            dog.Reset();
            PreviewDog();
            _breedWait = BreedRestSeconds;
        }
        else if (_settings is not null)
        {
            _settings.Reset();
            Preview();
        }
        ShowPage();
    }

    private void PreviewDog()
    {
        if (_dog is null) return;
        GameCharacterMorphs.PreviewDog(_player, _dog.Look());
        ShowPage();
    }

    private void SendBreed(double delta, bool now)
    {
        if (_dog is not { HasDog: true } dog || dog.Breed < 0 || dog.Breed == _sentBreed) return;
        _breedWait -= delta;
        if (!now && _breedWait > 0) return;
        _sentBreed = dog.Breed;
        HostBridge.PostModCommand("run_lua " + BreedCommand(_sentBreed));
    }

    public static string BreedCommand(int breed) => FormattableString.Invariant(
        $"if RefiiMorphMirror and RefiiMorphMirror.SetBreed then RefiiMorphMirror.SetBreed({breed}) end");

    private void RestoreDog()
    {
        if (_dog is null) return;
        GameCharacterMorphs.PreviewDog(_player, null);
        if (_dog.OpenedBreed >= 0 && _sentBreed != _dog.OpenedBreed)
        {
            _sentBreed = _dog.OpenedBreed;
            HostBridge.PostModCommand("run_lua " + BreedCommand(_sentBreed));
        }
    }

    private void EndDrag()
    {
        _mouseTurn = 0;
        if (!_dragging) return;
        _dragging = false;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        if (GetWindow().HasFocus()) Input.WarpMouse(_dragOrigin);
    }

    private void Adjust(int row, int direction)
    {
        if (_onDog && _dog is { HasDog: true } dog)
        {
            int breed = dog.Breed;
            if (!dog.Adjust(row, direction)) return;
            if (dog.Breed != breed) _breedWait = BreedRestSeconds;
            else PreviewDog();
            ShowPage();
        }
        else if (_settings?.Adjust(row, direction) == true) Preview();
    }

    private void RequestClose(bool save)
    {
        if (_settings is null || _closing) return;
        if (save)
        {
            GameCharacterMorphs.Apply(_player, _settings.Look());
            if (_dog is not null)
            {
                SendBreed(0, true);
                if (_dog.Look() is { } dogLook) GameCharacterMorphs.ApplyDog(_player, dogLook);
                else GameCharacterMorphs.PreviewDog(_player, null);
            }
        }
        else
        {
            _settings.RestoreMorphs();
            GameCharacterMorphs.Preview(_player, null);
            RestoreDog();
        }
        _closing = true;
        EndDrag();
    }

    internal void OnLeaveGame() => Close();

    private void Close()
    {
        if (_settings is null) return;
        bool requested = _closing;
        EndDrag();
        Command("End");
        _ignoreActive = true;
        _settings = null;
        if (!requested)
        {
            GameCharacterMorphs.Preview(_player, null);
            RestoreDog();
        }
        _dog = null;
        _onDog = false;
        _focus = 0;
        GiveWindowCamera();
        _second = false;
        if (_layer is not null) { _layer.Visible = false; _layer.QueueFree(); }
        _layer = null;
        _container = null;
        _uiCamera = null;
        _ui = null;
        _closing = false;
        GameInput.ReleaseForPhotoMode();
        Engine_UiKeyGlyphs.Update();
    }

    private static void Command(string method) => HostBridge.PostModCommand("run_lua if RefiiMorphMirror then RefiiMorphMirror." + method + "() end");

    public override void _Input(InputEvent input)
    {
        if (_settings is null) return;
        // The touchscreen's pointer (the emulation device) is touch, not the mouse: it keeps the touch layout.
        bool touchPointer = input is InputEventMouse && input.Device == InputEvent.DeviceIdEmulation;
        if (!touchPointer && (input is InputEventKey { Pressed: true } or InputEventMouseButton { Pressed: true } ||
            input is InputEventMouseMotion moved && moved.Relative.LengthSquared() > 4)) Engine_UiInputMode.KeyboardMouse = true;
        else if (input is InputEventJoypadButton { Pressed: true } ||
            input is InputEventJoypadMotion axis && Math.Abs(axis.AxisValue) > 0.5f) Engine_UiInputMode.KeyboardMouse = false;
        if (!_closing && GameInput.PointerLive)
        {
            if (input is InputEventMouseButton { ButtonIndex: MouseButton.Right } right)
            {
                if (right.Pressed)
                {
                    _dragOrigin = right.Position;
                    _dragging = true;
                    _mouseTurn = 0;
                    Input.MouseMode = Input.MouseModeEnum.Captured;
                }
                else EndDrag();
            }
            else if (_dragging && input is InputEventMouseMotion motion)
                _mouseTurn += motion.ScreenRelative.X;
            else if (input is InputEventMouseButton { Pressed: true } wheel &&
                wheel.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
                _mouseZoom += (wheel.ButtonIndex == MouseButton.WheelUp ? 1 : -1) * wheel.Factor;
        }
        if (!_closing && !_dragging && input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click && _uiCamera is not null && _ui is not null)
        {
            Vector3 at = _uiCamera.ProjectRayOrigin(click.Position - _origin) - _ui.Position;
            int action = _ui.ActionAt(new Vector2(at.X, at.Y));
            if (action == 20) RequestClose(true);
            else if (action == 21) RequestClose(false);
            else if (action == 22) ResetPage();
            else if (action == Engine_UiMorphMirror.SwitchAction) SwitchPage();
            else if (action >= 0) Adjust(_ui.FirstRow + action / 2, action % 2 == 0 ? -1 : 1);
        }
        if (input is InputEventKey or InputEventMouseButton or InputEventMouseMotion or InputEventJoypadButton or InputEventJoypadMotion)
            GetViewport().SetInputAsHandled();
    }

    private static uint ReadButtons()
    {
        int pad = GameInput.LiveJoypadForPad(_pad);
        bool keys = GameInput.KeysLive;
        bool Down(Key key, JoyButton button) => keys && Input.IsPhysicalKeyPressed(key) || pad >= 0 && Input.IsJoyButtonPressed(pad, button);
        uint buttons = 0;
        if (Down(Key.Enter, JoyButton.A)) buttons |= 1;
        if (Down(Key.Escape, JoyButton.B) || _backRequested) buttons |= 2;
        _backRequested = false;
        if (Down(Key.R, JoyButton.X)) buttons |= 4;
        if (Down(Key.Up, JoyButton.DpadUp)) buttons |= 16;
        if (Down(Key.Down, JoyButton.DpadDown)) buttons |= 32;
        if (Down(Key.Left, JoyButton.DpadLeft)) buttons |= 64;
        if (Down(Key.Right, JoyButton.DpadRight)) buttons |= 128;
        if (Down(Key.Q, JoyButton.LeftShoulder) || keys && (Input.IsPhysicalKeyPressed(Key.Pageup) ||
            Input.IsPhysicalKeyPressed(Key.Bracketleft))) buttons |= 256;
        if (Down(Key.E, JoyButton.RightShoulder) || keys && (Input.IsPhysicalKeyPressed(Key.Tab) ||
            Input.IsPhysicalKeyPressed(Key.Pagedown) || Input.IsPhysicalKeyPressed(Key.Bracketright))) buttons |= 512;
        // The touch controls' D-pad: the same navigation bits as photo mode's.
        return buttons | (GameInput.DevicesLive ? GamePhotoMode.TouchDPad() : 0);
    }

    public override void _ExitTree()
    {
        Close();
        if (_current == this) _current = null;
    }
}

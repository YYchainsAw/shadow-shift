using UnityEngine;
using UnityEngine.InputSystem;

namespace ShadowShift
{
    public sealed class LevelSession : MonoBehaviour
    {
        private const float ShiftRejectionDuration = 2f;

        [SerializeField] private Camera viewCamera;
        [SerializeField] private PlayerCharacter character;
        [SerializeField] private SpriteRenderer characterVisual;
        [SerializeField] private SpotlightRail spotlight;
        [SerializeField, Tooltip("Optional. The second lamp takes over when the battery is charged and the player enters the handoff region.")]
        private SpotlightRail nextSpotlight;
        [SerializeField] private Collider2D lampHandoff;
        [SerializeField, Tooltip("Optional. Respawn here after failing once the second lamp has been taken over.")]
        private Transform lampRetryPoint;
        [SerializeField] private Transform spawnPoint;
        [SerializeField, Tooltip("Optional. Reaching this trigger completes the level.")]
        private Collider2D exit;
        [SerializeField, Tooltip("Optional. The fall boundary still applies without this trigger.")]
        private Collider2D hazard;
        [SerializeField, Tooltip("Optional hazard active only before the breakable floor is broken, preventing lower-floor softlocks.")]
        private Collider2D preBreakHazard;
        [SerializeField, Tooltip("Optional ordered checkpoints that preserve solved switches on automatic retry.")]
        private LevelCheckpoint[] checkpoints;
        [SerializeField] private FormObstacle[] obstacles;
        [SerializeField] private PhysicalSwitch fanSwitch;
        [SerializeField] private ShadowUpdraft updraft;
        [SerializeField] private ShadowWalkwaySwitch shadowSwitch;
        [SerializeField] private BreakableFloor breakableFloor;
        [SerializeField] private LightBattery battery;
        [SerializeField] private StageIntroController introController;
        [SerializeField, Min(0.01f)] private float shadowGracePeriod = 1f;
        [SerializeField] private bool followCharacter = true;
        [SerializeField] private float cameraLookAhead = 2f;
        [SerializeField] private float cameraMinX = -3f;
        [SerializeField] private float cameraMaxX = 29f;
        [SerializeField] private float fallBoundary = -3f;

        [Header("Sound Effects")]
        [SerializeField] private AudioSource soundEffects;
        [SerializeField] private AudioClip shiftSound;
        [SerializeField] private AudioClip floorBreakSound;
        [SerializeField] private AudioClip batteryReadySound;
        [SerializeField] private AudioClip lampHandoffSound;
        [SerializeField] private AudioClip roomCompleteSound;
        [SerializeField] private AudioClip switchPressSound;

        private CharacterFormController form;
        private PlayerAnimation characterAnimation;
        private SpotlightInput spotlightInput;
        private Vector2 suspendedVelocity;
        private float initialCameraSize;
        private ShiftRejection shiftRejection;
        private float shiftRejectionTimeRemaining;
        private bool canShift;
        private LevelCheckpoint activeCheckpoint;

        public StateMachine<LevelState> StateMachine { get; } = new();
        public LevelPlayingState PlayingState { get; private set; }
        public LevelPausedState PausedState { get; private set; }
        public LevelFailedState FailedState { get; private set; }
        public LevelCompletedState CompletedState { get; private set; }
        public string StateName => StateMachine.CurrentState.Name;
        internal int FailureCount { get; private set; }
        internal int FullResetVersion { get; private set; }
        internal bool IsShadow => form != null && form.IsShadow;
        internal bool CanShift => canShift;
        internal bool HasLampHandoff => battery != null && nextSpotlight != null && lampHandoff != null;
        internal bool ControlsNextSpotlight => HasLampHandoff && spotlightInput?.ControlledSpotlight == nextSpotlight;
        internal bool CanRetryAtLamp => ControlsNextSpotlight && lampRetryPoint != null;
        internal bool HasActiveCheckpoint => CanRetryAtLamp || activeCheckpoint != null;
        internal Vector3 PrimarySpotlightPosition => spotlight != null ? spotlight.WorldPosition : Vector3.zero;
        internal float PrimarySpotlightAngle => spotlight != null ? spotlight.transform.eulerAngles.z : 0f;
        internal bool IsExitUnlocked => (battery == null || battery.IsCharged) && (!HasLampHandoff || ControlsNextSpotlight);
        internal Vector3 LampHandoffPosition => lampHandoff.bounds.center;
        internal float? ShadowTimeRemaining => form != null && form.IsOutsideLight ? form.TimeRemaining : null;
        internal ShiftRejection ActiveShiftRejection => shiftRejectionTimeRemaining > 0f ? shiftRejection : ShiftRejection.None;
        internal bool PausePressed => Keyboard.current?.escapeKey.wasPressedThisFrame == true;
        internal bool IsTransitionActive => introController != null && introController.IsBusy;
        internal Camera ViewCamera => viewCamera;
        internal SpotlightRail PrimarySpotlight => spotlight;
        internal SpotlightRail ActiveSpotlight => ControlsNextSpotlight ? nextSpotlight : spotlight;

        private void Start()
        {
            initialCameraSize = viewCamera.orthographicSize;
            characterAnimation = characterVisual.GetComponent<PlayerAnimation>();
            form = new CharacterFormController(character.Collider, obstacles, shadowGracePeriod);
            spotlightInput = new SpotlightInput(spotlight);
            PlayingState = new LevelPlayingState(this);
            PausedState = new LevelPausedState(this);
            FailedState = new LevelFailedState(this);
            CompletedState = new LevelCompletedState(this);
            StateMachine.Initialize(PlayingState);
            RestartLevel();
            if (introController == null)
                introController = GetComponent<StageIntroController>();
            if (introController != null)
                introController.BeginIntro(this);
        }

        private void Update()
        {
            if (IsTransitionActive)
            {
                character.StopSteering();
                return;
            }

            if (Keyboard.current?.rKey.wasPressedThisFrame == true)
            {
                RestartLevel();
                return;
            }

            StateMachine.CurrentState.Update();
        }

        private void LateUpdate()
        {
            if (!followCharacter || StateMachine.CurrentState == PlayingState)
                UpdateCamera();
        }

        private void FixedUpdate()
        {
            if (form != null && StateMachine.CurrentState == PlayingState && breakableFloor != null
                && breakableFloor.TryBreak(character, form.IsShadow))
            {
                character.InvalidateGroundCache();
                PlaySound(floorBreakSound);
            }
        }

        internal void UpdateGameplay()
        {
            Mouse mouse = Mouse.current;
            if (HasLampHandoff && nextSpotlight.IsPowered && !ControlsNextSpotlight && Overlaps(lampHandoff))
            {
                spotlightInput.Select(nextSpotlight, mouse);
                battery.SetExitPower(true);
                PlaySound(lampHandoffSound, 0.72f);
            }
            spotlightInput.Update(mouse);

            Vector2 footPosition = character.FootPosition;
            bool isLit = IsLitAt(footPosition, out bool isLitByNextSpotlight);
            shiftRejectionTimeRemaining = isLit && shiftRejection == ShiftRejection.NeedsLight
                ? 0f
                : Mathf.Max(0f, shiftRejectionTimeRemaining - Time.deltaTime);

            Keyboard keyboard = Keyboard.current;
            if (keyboard?.leftShiftKey.wasPressedThisFrame == true)
            {
                shiftRejection = form.TryShift(isLit);
                shiftRejectionTimeRemaining = shiftRejection == ShiftRejection.None ? 0f : ShiftRejectionDuration;
                character.SetShadowForm(form.IsShadow);
                if (shiftRejection == ShiftRejection.None)
                    PlaySound(shiftSound, 0.75f);
            }

            // Computed once per frame for the prompt instead of on every read.
            canShift = form.CheckShift(form.IsShadow || isLit) == ShiftRejection.None;

            bool expired = form.UpdateStability(isLit, Time.deltaTime);
            bool hitPreBreakHazard = breakableFloor != null && !breakableFloor.IsBroken && Overlaps(preBreakHazard);
            if (expired || footPosition.y < fallBoundary || Overlaps(hazard) || hitPreBreakHazard)
            {
                StateMachine.ChangeState(FailedState);
                return;
            }

            UpdateCheckpoints();

            if (battery != null && (breakableFloor == null || breakableFloor.IsBroken)
                && battery.ChargeFrom(spotlight, Time.deltaTime))
            {
                if (HasLampHandoff)
                {
                    nextSpotlight.SetPowered(true);
                    spotlight.SetPowered(false);
                    spotlightInput.Select(nextSpotlight, mouse);
                }
                battery.SetExitPower(IsExitUnlocked);
                PlaySound(batteryReadySound, 0.6f);
            }

            if (IsExitUnlocked && (!HasLampHandoff || (form.IsShadow && isLitByNextSpotlight)) && Overlaps(exit))
            {
                StateMachine.ChangeState(CompletedState);
                PlaySound(roomCompleteSound, 0.9f);
                return;
            }

            UpdateUpdraft();
            if (shadowSwitch != null && shadowSwitch.TryPress(footPosition, form.IsShadow))
            {
                form.ApplyCollisionRules(form.IsShadow);
                character.InvalidateGroundCache();
                PlaySound(switchPressSound, 0.85f);
            }

            if (form.IsOutsideLight)
                character.StopSteering();
            else
                UpdateCharacterInput(keyboard);

            UpdateCharacterVisual();
        }

        private bool IsLitAt(Vector2 position, out bool isLitByNextSpotlight)
        {
            isLitByNextSpotlight = HasLampHandoff && nextSpotlight.Contains(position);
            return isLitByNextSpotlight || spotlight.Contains(position);
        }

        private bool Overlaps(Collider2D trigger)
        {
            return trigger != null && trigger.enabled && character.Collider.Distance(trigger).isOverlapped;
        }

        private void UpdateCheckpoints()
        {
            if (checkpoints == null)
                return;

            foreach (LevelCheckpoint checkpoint in checkpoints)
            {
                if (checkpoint != null && (activeCheckpoint == null || checkpoint.Order >= activeCheckpoint.Order)
                    && checkpoint.Overlaps(character.Collider))
                    activeCheckpoint = checkpoint;
            }
        }

        private bool HasMechanismProgress()
        {
            return (fanSwitch != null && fanSwitch.IsPressed)
                || (shadowSwitch != null && shadowSwitch.IsPressed)
                || (breakableFloor != null && breakableFloor.IsBroken)
                || (battery != null && battery.ChargeProgress > 0f);
        }

        internal void PlayIntroSound(AudioClip clip, float volumeScale = 1f) => PlaySound(clip, volumeScale);

        internal void BeginNextLevelTransition(string nextScenePath, CanvasGroup completionPanel)
        {
            if (introController == null)
                introController = GetComponent<StageIntroController>();

            if (introController != null)
                introController.BeginOutro(this, completionPanel, nextScenePath);
            else
                StageTransition.TransitionToScene(nextScenePath, 1f);
        }

        private void PlaySound(AudioClip clip, float volumeScale = 1f)
        {
            if (soundEffects != null && clip != null)
                soundEffects.PlayOneShot(clip, volumeScale);
        }

        private void UpdateUpdraft()
        {
            if (updraft == null)
                return;

            if (fanSwitch != null && fanSwitch.TryPress(character.Collider, form.IsShadow))
            {
                updraft.SetActive(true);
                PlaySound(switchPressSound, 0.85f);
            }

            character.SetUpdraft(form.IsShadow ? updraft : null, spotlight, HasLampHandoff ? nextSpotlight : null);
        }

        private void UpdateCharacterInput(Keyboard keyboard)
        {
            float movement = 0f;
            if (keyboard != null)
            {
                if (keyboard.aKey.isPressed)
                    movement -= 1f;
                if (keyboard.dKey.isPressed)
                    movement += 1f;
                if (keyboard.spaceKey.wasPressedThisFrame)
                    character.RequestJump();
            }

            character.SetMoveInput(movement);
        }

        private void UpdateCamera()
        {
            if (!followCharacter)
            {
                float halfMapWidth = (cameraMaxX - cameraMinX) * 0.5f;
                viewCamera.orthographicSize = Mathf.Max(initialCameraSize, halfMapWidth / viewCamera.aspect);
                return;
            }

            float halfWidth = viewCamera.orthographicSize * viewCamera.aspect;
            float left = cameraMinX + halfWidth;
            float right = cameraMaxX - halfWidth;
            float center = left <= right
                ? Mathf.Clamp(character.transform.position.x + cameraLookAhead, left, right)
                : (cameraMinX + cameraMaxX) / 2f;
            Vector3 position = viewCamera.transform.position;
            position.x = center;
            viewCamera.transform.position = position;
        }

        private void UpdateCharacterVisual()
        {
            bool usesFormSprites = characterAnimation != null && characterAnimation.HasShadowAnimations;
            if (usesFormSprites)
                characterAnimation.SetShadowForm(form.IsShadow);

            if (form.IsOutsideLight)
                characterVisual.color = new Color32(255, 134, 118, 255);
            else if (usesFormSprites)
                characterVisual.color = Color.white;
            else
                characterVisual.color = form.IsShadow ? new Color32(133, 232, 237, 255) : new Color32(255, 240, 210, 255);
        }

        internal void RestartLevel()
        {
            RestartLevelInternal(true);
        }

        private void RestartLevelInternal(bool resetFailures)
        {
            if (resetFailures)
            {
                FailureCount = 0;
                FullResetVersion++;
            }

            activeCheckpoint = null;
            if (shadowSwitch != null)
                shadowSwitch.ResetSwitch();
            if (breakableFloor != null)
                breakableFloor.ResetFloor();
            if (battery != null)
                battery.ResetCharge();
            spotlight.ResetPosition();
            spotlight.SetPowered(true);
            if (nextSpotlight != null)
            {
                nextSpotlight.ResetPosition();
                nextSpotlight.SetPowered(false);
            }
            spotlightInput.Select(spotlight, Mouse.current);
            if (fanSwitch != null)
                fanSwitch.ResetSwitch();
            if (updraft != null)
                updraft.SetActive(false);
            ResetPlayerAt(spawnPoint);
        }

        internal void RestartAfterFailure()
        {
            FailureCount++;

            if (CanRetryAtLamp)
            {
                nextSpotlight.ResetPosition();
                ResetPlayerAt(lampRetryPoint);
                return;
            }

            if (activeCheckpoint != null || HasMechanismProgress())
            {
                ResetPlayerAt(activeCheckpoint != null ? activeCheckpoint.RespawnTransform : spawnPoint);
                return;
            }

            RestartLevelInternal(false);
        }

        private void ResetPlayerAt(Transform point)
        {
            ResumeSimulation();
            if (soundEffects != null)
                soundEffects.Stop();
            shiftRejection = ShiftRejection.None;
            shiftRejectionTimeRemaining = 0f;
            canShift = false;
            character.ResetMotion(point.position);
            Physics2D.SyncTransforms();
            form.Reset();
            character.SetShadowForm(form.IsShadow);
            UpdateCharacterVisual();
            UpdateCamera();
            StateMachine.ChangeState(PlayingState);
        }

        internal void SuspendSimulation()
        {
            character.ClearInput();
            suspendedVelocity = character.Body.linearVelocity;
            character.SimulationEnabled = false;
            character.Body.simulated = false;
            spotlightInput.Reset(Mouse.current);
        }

        internal void ResumeSimulation()
        {
            if (!character.Body.simulated)
            {
                character.Body.simulated = true;
                character.Body.linearVelocity = suspendedVelocity;
                form.ApplyCollisionRules(form.IsShadow);
                character.InvalidateGroundCache();
            }

            character.ClearInput();
            character.SimulationEnabled = true;
            spotlightInput.Reset(Mouse.current);
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            if (!hasFocus && spotlightInput != null && StateMachine.CurrentState == PlayingState)
            {
                character.StopSteering();
                spotlightInput.Reset(Mouse.current);
            }
        }
    }
}

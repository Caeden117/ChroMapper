using Beatmap.Base;
using UnityEngine;
using Random = UnityEngine.Random;

// A pair must consume all three event types in one ordered timeline. Independent managers
// cannot reconstruct switch events or the other side when the playhead is scrubbed backwards.
public class LightPairRotationEffect : BasicMovementEffect<LightPairRotationStateData>
{
    public int LeftEventType;
    public int RightEventType;
    public int SwitchEventType = -1;
    public LightPairRotation Visual;

    private System.Func<float, float> positionSampler;
    private TrackLaneRing parentRing;
    private TrackLaneRingsPositionEffect parentRingPositionEffect;
    private int parentRingIndex = -1;

    public void BindPositionSampler(System.Func<float, float> sampler)
    {
        positionSampler = sampler;
    }

    private float GetDefaultPositionZ(float callbackSeconds)
    {
        if (parentRingPositionEffect != null
            && parentRingPositionEffect.TrySampleRingLocalPositionZ(parentRingIndex, callbackSeconds, out var localZ))
        {
            var ringTransform = parentRing.CachedTransform != null ? parentRing.CachedTransform : parentRing.transform;
            var ringLocalPosition = new Vector3(parentRing.PositionOffset.x, parentRing.PositionOffset.y, localZ);
            var ringWorldZ = ringTransform.parent != null
                ? ringTransform.parent.TransformPoint(ringLocalPosition).z
                : ringLocalPosition.z;
            return ringWorldZ + (Visual.transform.position.z - ringTransform.position.z);
        }

        return Visual.transform.position.z;
    }

    private void Awake()
    {
        if (Visual == null)
            Visual = GetComponent<LightPairRotation>();
    }

    // Finalize builder-assigned dependencies before snapshot construction.
    public override void Initialize()
    {
        if (Visual == null)
            throw new System.InvalidOperationException(
                $"LightPairRotationEffect on '{name}' has no LightPairRotation visual.");

        if (parentRingPositionEffect != null)
            parentRingPositionEffect.UnregisterDependentPairRotation(this);

        parentRing = null;
        parentRingPositionEffect = null;
        parentRingIndex = -1;
        if (Visual.UseZPositionForAngleOffset)
        {
            var ring = Visual.GetComponentInParent<TrackLaneRing>();
            var manager = ring != null ? ring.ParentManager : null;
            var ringPositionEffect = manager != null ? manager.GetComponent<TrackLaneRingsPositionEffect>() : null;
            if (ringPositionEffect != null
                && (ringPositionEffect.Visual == null || ringPositionEffect.Visual.enabled)
                && manager.Rings != null)
            {
                var ringIndex = manager.Rings.IndexOf(ring);
                if (ringIndex >= 0)
                {
                    parentRing = ring;
                    parentRingPositionEffect = ringPositionEffect;
                    parentRingIndex = ringIndex;
                    parentRingPositionEffect.RegisterDependentPairRotation(this);
                }
            }
        }

        Visual.Initialize();
        base.Initialize();
    }

    private void OnDestroy()
    {
        if (parentRingPositionEffect != null)
            parentRingPositionEffect.UnregisterDependentPairRotation(this);
    }

    protected override LightPairRotationStateData CreateState(BaseEvent data) => new(data);

    protected override void ComputeSnapshot(LightPairRotationStateData previous, LightPairRotationStateData current)
    {
        if (previous == null)
        {
            // The sentinel records both serialized rest angles so evaluating before the first
            // event never depends on whichever transform happened to be rendered previously.
            current.LeftStartAngle = Visual.StartRotation;
            current.RightStartAngle = -current.LeftStartAngle;
            current.LeftAngle = current.LeftStartAngle;
            current.RightAngle = current.RightStartAngle;
            current.LeftSpeed = 0f;
            current.RightSpeed = 0f;
            current.LeftEnabled = false;
            current.RightEnabled = false;
            current.OverrideRandomValues = Visual.OverrideRandomValues;
            // Beat Saber numbers sameTypeIndex from 1 (BasicBeatmapEventData.SetFirstSameTypeIndex),
            // so the first switch event must evaluate the parity as odd
            current.SwitchEventIndex = 1;
            current.RandomStartRotation = 0f;
            current.RandomDirection = 1f;
            current.HasRandom = false;
            current.CallbackSeconds = 0f;
            return;
        }

        // Basic events dispatch in LateUpdate. Preserve the previous state until the deterministic 90 Hz callback.
        var authoredSeconds = Atsc.GetSecondsFromBeat(current.StartTime);
        current.CallbackSeconds = TimeHelper.GetPreviewCallbackSeconds(authoredSeconds);
        // Multiple authored events reached by one callback must all expose the same pre-callback state.
        var sharesCallback = previous.CallbackSeconds == current.CallbackSeconds;
        current.PreviousLeftAngle = sharesCallback ? previous.PreviousLeftAngle : previous.LeftAngle;
        current.PreviousRightAngle = sharesCallback ? previous.PreviousRightAngle : previous.RightAngle;
        current.PreviousLeftSpeed = sharesCallback ? previous.PreviousLeftSpeed : previous.LeftSpeed;
        current.PreviousRightSpeed = sharesCallback ? previous.PreviousRightSpeed : previous.RightSpeed;
        current.PreviousLeftEnabled = sharesCallback ? previous.PreviousLeftEnabled : previous.LeftEnabled;
        current.PreviousRightEnabled = sharesCallback ? previous.PreviousRightEnabled : previous.RightEnabled;
        current.PreviousCallbackSeconds = sharesCallback
            ? previous.PreviousCallbackSeconds
            : previous.CallbackSeconds;
        var deltaSeconds = current.CallbackSeconds - previous.CallbackSeconds;
        current.LeftAngle = GetAngle(previous.LeftAngle, previous.LeftSpeed, previous.LeftEnabled, deltaSeconds);
        current.RightAngle = GetAngle(previous.RightAngle, previous.RightSpeed, previous.RightEnabled, deltaSeconds);
        current.LeftSpeed = previous.LeftSpeed;
        current.RightSpeed = previous.RightSpeed;
        current.LeftStartAngle = previous.LeftStartAngle;
        current.RightStartAngle = previous.RightStartAngle;
        current.LeftEnabled = previous.LeftEnabled;
        current.RightEnabled = previous.RightEnabled;
        current.OverrideRandomValues = previous.OverrideRandomValues;
        current.SwitchEventIndex = previous.SwitchEventIndex;

        if (current.Base.Type == SwitchEventType)
        {
            current.OverrideRandomValues = current.SwitchEventIndex % 2 == 1;
            current.SwitchEventIndex++;
        }

        ResolveRandom(previous, current);

        // OEM dispatch gives left and right precedence when event identifiers overlap with
        // the optional switch identifier, although the switch parity above still advances.
        if (current.Base.Type == LeftEventType)
        {
            ApplyRotationEvent(current, true);
        }
        else if (current.Base.Type == RightEventType)
        {
            ApplyRotationEvent(current, false);
        }
        else if (current.Base.Type == SwitchEventType)
        {
            ApplySwitchEvent(current);
        }
    }

    protected override void ApplyVisual(
        float beat,
        float seconds,
        LightPairRotationStateData current,
        LightPairRotationStateData next)
    {
        // Angles are derived directly from the snapshot and arbitrary song time so pause,
        // rewind, and large seeks never rely on MonoBehaviour.Update or Time.deltaTime.
        var songSeconds = Atsc.GetSecondsFromBeat(beat);
        var beforeCallback = songSeconds < current.CallbackSeconds;
        var leftAngle = beforeCallback
            ? GetAngle(
                current.PreviousLeftAngle,
                current.PreviousLeftSpeed,
                current.PreviousLeftEnabled,
                songSeconds - current.PreviousCallbackSeconds)
            : GetAngle(
                current.LeftAngle,
                current.LeftSpeed,
                current.LeftEnabled,
                songSeconds - current.CallbackSeconds);
        var rightAngle = beforeCallback
            ? GetAngle(
                current.PreviousRightAngle,
                current.PreviousRightSpeed,
                current.PreviousRightEnabled,
                songSeconds - current.PreviousCallbackSeconds)
            : GetAngle(
                current.RightAngle,
                current.RightSpeed,
                current.RightEnabled,
                songSeconds - current.CallbackSeconds);
        Visual.Apply(leftAngle, rightAngle);
    }

    private void ResolveRandom(LightPairRotationStateData previous, LightPairRotationStateData current)
    {
        // Key randomness to the same preview frame used for callback timing.
        var callbackFrame = TimeHelper.GetPreviewRenderIndex(Atsc.GetSecondsFromBeat(current.StartTime));
        if (previous.HasRandom && previous.RandomCallbackFrame == callbackFrame)
        {
            // Beat Saber generates one random pair per callback frame, including distinct
            // authored times crossed by the same deterministic preview callback.
            current.RandomStartRotation = previous.RandomStartRotation;
            current.RandomDirection = previous.RandomDirection;
            current.RandomCallbackFrame = callbackFrame;
            current.HasRandom = true;
            return;
        }

        if (current.HasRandom && !current.OverrideRandomValues)
            return;

        if (current.OverrideRandomValues)
        {
            // The deterministic override must follow edited track poses when the chain is rebuilt.
            // TODO this is better but still not quite right, need to use these diag logs compared to in game positions to figure out why we still slightly desync (if its even possible not to desync at all)
            current.RandomDirection = 1f;
            current.RandomStartRotation = callbackFrame % 360;
            if (Visual.UseZPositionForAngleOffset)
            {
                var callbackBeat = Atsc.GetBeatFromSeconds(current.CallbackSeconds);
                var jsonTime = (float)BeatSaberSongContainer.Instance.Map.SongBpmTimeToJsonTime(callbackBeat);
                var positionZ = positionSampler != null
                    ? positionSampler(jsonTime)
                    : GetDefaultPositionZ(current.CallbackSeconds);
                current.RandomStartRotation += positionZ * Visual.ZPositionAngleOffsetScale;
            }
        }
        else
        {
            current.RandomDirection = Random.value < 0.5f ? 1f : -1f;
            current.RandomStartRotation = Random.Range(0f, 360f);
        }

        current.RandomCallbackFrame = callbackFrame;
        current.HasRandom = true;
    }

    private void ApplyRotationEvent(LightPairRotationStateData state, bool left)
    {
        var eventValue = state.Base.Value;
        var resolvedSpeed = (float)eventValue;
        var lockRotation = state.Base.CustomLockRotation == true;

        if (eventValue > 0)
        {
            // Heck gives the modern speed key precedence over V2 preciseSpeed.
            if (state.Base.CustomSpeed.HasValue)
                resolvedSpeed = state.Base.CustomSpeed.Value;
            else if (state.Base.CustomPreciseSpeed.HasValue)
                resolvedSpeed = state.Base.CustomPreciseSpeed.Value;
        }

        var direction = left ? state.RandomDirection : -state.RandomDirection;
        if (state.Base.CustomDirection.HasValue)
        {
            // Chroma mirrors explicit direction by side: dir 0 is negative-left and
            // positive-right, dir 1 is the inverse, and unknown values keep the side default.
            direction = state.Base.CustomDirection.Value switch
            {
                0 => left ? -1f : 1f,
                1 => left ? 1f : -1f,
                _ => direction
            };
        }

        if (eventValue == 0)
        {
            // Chroma's lock extension disables motion but deliberately retains the reached
            // angle; without lock, Beat Saber resets only the relevant side to its rest angle.
            if (left)
            {
                state.LeftEnabled = false;
                if (!lockRotation)
                    state.LeftAngle = state.LeftStartAngle;
            }
            else
            {
                state.RightEnabled = false;
                if (!lockRotation)
                    state.RightAngle = state.RightStartAngle;
            }

            return;
        }

        if (eventValue < 0)
            return;

        // Positive events restart only their addressed side at the shared random offset;
        // custom speed scales later motion without changing that event classification.
        if (left)
        {
            state.LeftEnabled = true;
            if (!lockRotation)
                state.LeftAngle = state.RandomStartRotation + state.LeftStartAngle;
            state.LeftSpeed = resolvedSpeed * 20f * direction;
        }
        else
        {
            state.RightEnabled = true;
            if (!lockRotation)
                state.RightAngle = -state.RandomStartRotation + state.RightStartAngle;
            state.RightSpeed = resolvedSpeed * 20f * direction;
        }
    }

    private static void ApplySwitchEvent(LightPairRotationStateData state)
    {
        // OEM switches reposition both sides even when disabled and normalize their existing
        // speed signs; preserving enabled flags keeps stopped lasers stopped after the switch.
        state.LeftAngle = state.RandomStartRotation + state.LeftStartAngle;
        state.RightAngle = -state.RandomStartRotation + state.RightStartAngle;
        state.LeftSpeed = Mathf.Abs(state.LeftSpeed);
        state.RightSpeed = -Mathf.Abs(state.RightSpeed);
    }

    private static float GetAngle(float angle, float speed, bool enabled, float seconds) =>
        angle + (enabled ? speed * seconds : 0f);
}

// Every node owns a complete pair snapshot because either side or the switch can change the
// future of both transforms, and partial snapshots cannot be safely recomputed after edits.
public class LightPairRotationStateData : BasicMovementStateData
{
    public float LeftAngle;
    public float RightAngle;
    public float LeftSpeed;
    public float RightSpeed;
    public float RandomStartRotation;
    public float RandomDirection;
    public float LeftStartAngle;
    public float RightStartAngle;
    public bool LeftEnabled;
    public bool RightEnabled;
    public bool OverrideRandomValues;
    public bool HasRandom;
    public int SwitchEventIndex;
    public int RandomCallbackFrame;
    public float CallbackSeconds;
    public float PreviousLeftAngle;
    public float PreviousRightAngle;
    public float PreviousLeftSpeed;
    public float PreviousRightSpeed;
    public float PreviousCallbackSeconds;
    public bool PreviousLeftEnabled;
    public bool PreviousRightEnabled;

    public LightPairRotationStateData(BaseEvent data) : base(data)
    {
    }
}

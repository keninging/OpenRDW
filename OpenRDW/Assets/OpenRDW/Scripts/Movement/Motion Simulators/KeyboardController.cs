using UnityEngine;
using System.Collections;


public class KeyboardController : MonoBehaviour {

    private GlobalConfiguration globalConfiguration;
    private RedirectionManager redirectionManager;
    private MovementManager movementManager;    
    private NetworkManager networkManager;

    [Tooltip("Auto-Adjust automatically counters curvature as human naturally would.")]
    [SerializeField]
    bool useAutoAdjust = true;

    float lastCurvatureApplied = 0;
    float lastRotationApplied = 0;    

    private int lastTourMotionFrame = -1;
    private float lastTourSpeed;
    private bool lastTourMoving;

    internal float TourSpeedMetersPerSecond => lastTourMotionFrame == Time.frameCount ? lastTourSpeed : 0f;
    internal bool TourMoving => lastTourMotionFrame == Time.frameCount && lastTourMoving;

#if UNITY_EDITOR
    internal static System.Func<KeyCode, bool> TestInput;
#endif

    private static bool IsKeyPressed(KeyCode key)
    {
#if UNITY_EDITOR
        if (TestInput != null)
            return TestInput(key);
#endif
        return Input.GetKey(key);
    }

    private void Awake()
    {
        redirectionManager = GetComponentInParent<RedirectionManager>();
        movementManager = GetComponentInParent<MovementManager>();
        globalConfiguration = GetComponentInParent<GlobalConfiguration>();
        networkManager = globalConfiguration.GetComponentInChildren<NetworkManager>(true);
    }

    public void MakeOneStepKeyboardMovement() {        
        if (!globalConfiguration.avatarIsWalking
            || globalConfiguration.movementController != GlobalConfiguration.MovementController.Keyboard
            || globalConfiguration.currentShownAvatarId != movementManager.avatarId
            || (globalConfiguration.networkingMode && networkManager.avatarId != movementManager.avatarId)
            || movementManager.ShouldHoldTourMovement)
            return;
        
        Vector3 userForward = Utilities.FlattenedDir3D(transform.forward);
        Vector3 userRight = Utilities.FlattenedDir3D(transform.right);
        var deltaTime = redirectionManager.GetDeltaTime();

        var ts = globalConfiguration.translationSpeed;
        var rs = globalConfiguration.rotationSpeed;

        bool tourTrial = movementManager.IsTourTrial;
        if (tourTrial && redirectionManager.trackingSpace == null)
            return;

        Vector3 initialPosition = transform.position;
        Quaternion initialRotation = transform.rotation;
        Vector3 translation = Vector3.zero;

        if (IsKeyPressed(KeyCode.W))
        {
            translation += ts * deltaTime * userForward;
        }
        if (IsKeyPressed(KeyCode.S))
        {
            translation -= ts * deltaTime * userForward;
        }
        if (IsKeyPressed(KeyCode.D))
        {
            translation += ts * deltaTime * userRight;
        }
        if (IsKeyPressed(KeyCode.A))
        {
            translation -= ts * deltaTime * userRight;
        }

        if (!tourTrial || CanTranslateInTour(initialPosition, translation))
            transform.Translate(translation, Space.World);

        if (IsKeyPressed(KeyCode.UpArrow))
        {
            transform.Rotate(userRight, -rs * deltaTime, Space.World);
        }
        if (IsKeyPressed(KeyCode.DownArrow))
        {
            transform.Rotate(userRight, rs * deltaTime, Space.World);
        }
        if (IsKeyPressed(KeyCode.RightArrow))
        {
            transform.Rotate(Vector3.up, rs * deltaTime, Space.World);
        }
        if (IsKeyPressed(KeyCode.LeftArrow))
        {
            transform.Rotate(Vector3.up, -rs * deltaTime, Space.World);
        }


        if (useAutoAdjust)
        {
            transform.Rotate(Vector3.up, -lastCurvatureApplied, Space.World);
            lastCurvatureApplied = 0; // We set it to zero meaning we applied what was last placed. This prevents constant application of rotation when curvature isn't applied.

            transform.Rotate(Vector3.up, -lastRotationApplied, Space.World);
            lastRotationApplied = 0; // We set it to zero meaning we applied what was last placed. This prevents constant application of rotation when rotation isn't applied.

        }

        if (tourTrial)
        {
            // Record the physical input step before gain injection changes the virtual pose.
            // A decision waiting across frames has no new input sample.
            Vector2 from = KeyboardTourStateMonitor.ToTrackingSpacePosition(redirectionManager.trackingSpace,
                initialPosition);
            Vector2 to = KeyboardTourStateMonitor.ToTrackingSpacePosition(redirectionManager.trackingSpace,
                transform.position);
            lastTourMotionFrame = Time.frameCount;
            lastTourSpeed = KeyboardTourStateMonitor.CalculateSpeed(from, to, deltaTime);
            float rotationDegrees = Quaternion.Angle(initialRotation, transform.rotation);
            lastTourMoving = lastTourSpeed > 0.05f || rotationDegrees > 0.01f;
        }
    }

    private bool CanTranslateInTour(Vector3 worldPosition, Vector3 worldTranslation)
    {
        if (redirectionManager.trackingSpace == null)
            return false;

        // The net WASD displacement can be sideways or backwards relative to the head.
        // Check its actual swept path in the same physical geometry used by OpenRDW.
        Vector2 from = KeyboardTourStateMonitor.ToTrackingSpacePosition(redirectionManager.trackingSpace,
            worldPosition);
        Vector2 to = KeyboardTourStateMonitor.ToTrackingSpacePosition(redirectionManager.trackingSpace,
            worldPosition + worldTranslation);
        return KeyboardTourStateMonitor.TryMeasureStepClearance(from, to, globalConfiguration.trackingSpacePoints,
            globalConfiguration.obstaclePolygons, out float clearance) && clearance > 0f;
    }

    public void SetLastCurvature(float rotationInDegrees)
    {
        lastCurvatureApplied = rotationInDegrees;
    }

    public void SetLastRotation(float rotationInDegrees)
    {
        lastRotationApplied = rotationInDegrees;
    }
}

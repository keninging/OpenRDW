using UnityEngine;
using System.Collections;
using PathSeedChoice = GlobalConfiguration.PathSeedChoice;

public class SimulatedWalker : MonoBehaviour {

    private GlobalConfiguration globalConfiguration;
    private RedirectionManager redirectionManager;

    [HideInInspector]
    public MovementManager movementManager;

    private void Awake()
    {
        globalConfiguration = GetComponentInParent<GlobalConfiguration>();
        redirectionManager = GetComponentInParent<RedirectionManager>();
        movementManager = GetComponentInParent<MovementManager>();
    }
    // Use this for initialization
    void Start () {
	
	}
	
	// Update is called once per frame

    public void UpdateSimulatedWalker() {
        //experiment is not running
        if (!redirectionManager.globalConfiguration.experimentInProgress)
            return;
        if (redirectionManager.globalConfiguration.avatarIsWalking)
        {
            if (redirectionManager.globalConfiguration.movementController == GlobalConfiguration.MovementController.AutoPilot)
            {                
                if (!redirectionManager.inReset)
                {                    
                    if (!movementManager.ShouldHoldTourMovement && !redirectionManager.resetter.IfCollisionHappens()) {
                        if (!movementManager.IsTourTrial && movementManager.pathSeedChoice == PathSeedChoice.RealUserPath) {
                            GetPosDirAndSet();
                        }
                        else{
                            TurnAndWalkToWaypoint();
                        }                        
                    }                        
                }                
                else
                {//in reset
                    redirectionManager.resetter.SimulatedWalkerUpdate();
                }
            }
            else if (redirectionManager.globalConfiguration.movementController == GlobalConfiguration.MovementController.Keyboard)
            {                
                if (!redirectionManager.inReset)
                {                    
                    if (!redirectionManager.resetter.IfCollisionHappens())
                        redirectionManager.keyboardController.MakeOneStepKeyboardMovement();
                }                
                else
                {//in reset
                    redirectionManager.resetter.SimulatedWalkerUpdate();
                }                
            }
        }
    }
    //calculate position/rotation and set
    public void GetPosDirAndSet() {
        if (movementManager.ifMissionComplete|| movementManager.waypointIterator ==0)
            return;
        var waypointIterator = movementManager.waypointIterator;
        var p = movementManager.waypoints[waypointIterator - 1];
        var q = movementManager.waypoints[waypointIterator];
        var pos = p + (q - p) * (redirectionManager.redirectionTime - movementManager.accumulatedWaypointTime) / (movementManager.samplingIntervals[waypointIterator]);
        var dir = (q - p).normalized;
        transform.position = Utilities.UnFlatten(pos, transform.position.y);
        if (dir.magnitude != 0)
            transform.forward = Utilities.UnFlatten(dir);
    }
    public void TurnAndWalkToWaypoint()
    {
        GetDistanceAndRotationToWaypoint(out float angle, out Vector3 toTarget);
        RotateIfNecessary(angle, toTarget);
        WalkIfPossible(angle, toTarget);
    }

    public void RotateIfNecessary(float rotationToTargetInDegrees, Vector3 userToTargetVectorFlat)
    {
        float rotation = RDWPredictionMath.WalkerRotation(rotationToTargetInDegrees, userToTargetVectorFlat,
            redirectionManager.GetDeltaTime(), globalConfiguration.rotationSpeed);
        if (rotation != 0f)
            RotateInPlace(rotation);
    }

    public void RotateInPlace(float rotateAngle)
    {
        transform.Rotate(Vector3.up, rotateAngle, Space.World);
    }

    public void WalkIfPossible(float rotationToTargetInDegrees, Vector3 userToTargetVectorFlat)
    {
        float distance = RDWPredictionMath.WalkerTranslation(rotationToTargetInDegrees, userToTargetVectorFlat,
            redirectionManager.GetDeltaTime(), globalConfiguration.translationSpeed);
        if (distance > 0f)
            transform.Translate(distance * Utilities.FlattenedPos3D(redirectionManager.currDir).normalized, Space.World);
    }

    //get rotation and translation vector
    void GetDistanceAndRotationToWaypoint(out float rotationToTargetInDegrees, out Vector3 userToTargetVectorFlat)
    {
        //vector between the avatar to the next target
        userToTargetVectorFlat = Utilities.FlattenedPos3D(redirectionManager.targetWaypoint.position - redirectionManager.currPos);
        //rotation angle needed
        rotationToTargetInDegrees = Utilities.GetSignedAngle(Utilities.FlattenedDir3D(redirectionManager.currDir), userToTargetVectorFlat);
    }

}

using UnityEngine;
using UnityEngine.UI;
using System.Collections;
using System.Collections.Generic;

public abstract class Resetter : MonoBehaviour {
    [HideInInspector]
    public RedirectionManager redirectionManager;

    [HideInInspector]
    public MovementManager simulationManager;

    //spin in place hint
    public Transform prefabHUD = null;

    public Transform instanceHUD;

    public int LastHudRotateDir { get; private set; }

    private void Awake()
    {
        simulationManager = GetComponent<MovementManager>();        
    }

    /// <summary>
    /// Function called when reset trigger is signalled, to see if resetter believes resetting is necessary.
    /// </summary>
    /// <returns></returns>
    public abstract bool IsResetRequired();

    public abstract void InitializeReset();

    public abstract void InjectResetting();

    public abstract void EndReset();

    //manipulation when update every reset
    public abstract void SimulatedWalkerUpdate();


    //rotate physical plane clockwise
    public void InjectRotation(float rotationInDegrees)
    {
        transform.RotateAround(Utilities.FlattenedPos3D(redirectionManager.headTransform.position), Vector3.up, rotationInDegrees);        
        GetComponentInChildren<KeyboardController>().SetLastRotation(rotationInDegrees);        
    }

    public void Initialize()
    {

    }

    public float GetDistanceToCenter()
    {
        return redirectionManager.currPosReal.magnitude;
    }
    
    public bool IfCollisionHappens()
    {
        var realPos = new Vector2(redirectionManager.currPosReal.x, redirectionManager.currPosReal.z);
        var realDir = new Vector2(redirectionManager.currDirReal.x, redirectionManager.currDirReal.z);
        GlobalConfiguration configuration = simulationManager.generalManager;
        float buffer = redirectionManager.globalConfiguration.RESET_TRIGGER_BUFFER;
        if (RDWPredictionMath.ApproachesPolygon(realPos, realDir, configuration.trackingSpacePoints, buffer))
            return true;

        foreach (var polygon in configuration.obstaclePolygons)
        {
            if (RDWPredictionMath.ApproachesPolygon(realPos, realDir, polygon, buffer))
                return true;
        }

        foreach (var user in configuration.redirectedAvatars)
        {
            if (user == gameObject)
                continue;
            if (IfCollideWithPoint(realPos, realDir, Utilities.FlattenedPos2D(user.GetComponent<RedirectionManager>().currPosReal)))
                return true;
        }
        return false;
    }

    //if collide with vertices
    public bool IfCollideWithPoint(Vector2 realPos, Vector2 realDir, Vector2 obstaclePoint)
    {
        return RDWPredictionMath.ApproachesPoint(realPos, realDir, obstaclePoint,
            redirectionManager.globalConfiguration.RESET_TRIGGER_BUFFER);
    }

    
    //initialize spin in place hint, rotateDir==1:rotate clockwise, otherwise, rotate counter clockwise
    public void SetHUD(int rotateDir)
    {
        LastHudRotateDir = rotateDir;   // 总是记录，供 TourHmdHud 读取

        bool isHmd = simulationManager?.generalManager?.movementController
                     == GlobalConfiguration.MovementController.HMD;
        if (!simulationManager.ifVisible || isHmd)
            return;   // HMD 模式：TourHmdHud 自行处理，此处不创建 TextMesh

        if (prefabHUD == null)
            prefabHUD = Resources.Load<Transform>("Resetter HUD");
        instanceHUD = Instantiate(prefabHUD);
        instanceHUD.SetParent(redirectionManager.headTransform, false);
        instanceHUD.localPosition = new Vector3(0f, 0f, 1f);
        instanceHUD.localRotation = Quaternion.identity;

        //rotate clockwise
        if (rotateDir == 1)
        {
            instanceHUD.GetComponent<TextMesh>().text = "Spin in Place\n→";
        }
        else
        {
            instanceHUD.GetComponent<TextMesh>().text = "Spin in Place\n←";
        }
    }

    //destroy HUD object
    public void DestroyHUD() {
        if (instanceHUD != null)
            Destroy(instanceHUD.gameObject);
    }
}

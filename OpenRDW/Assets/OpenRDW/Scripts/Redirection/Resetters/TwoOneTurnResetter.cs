using UnityEngine;
using System.Collections;
using System.Collections.Generic;


/// <summary>
/// This type of reset injects a 180 rotation. It will show a prompt to the user once at the full rotation is applied and the user is roughly looking at the original direction.
/// The method is simply doubling the rotation amount. No smoothing is applied. No specific rotation is enforced this way.
/// </summary>
public class TwoOneTurnResetter : Resetter {
    
    ///// <summary>
    ///// The user must return to her original orientation for the reset to let go. Up to this amount of error is allowed.
    ///// </summary>    

    float overallInjectedRotation;

    float requiredRotateAngle = 0;

    public override bool IsResetRequired()
    {
        return IfCollisionHappens();
    }
        
    public override void InitializeReset()
    {        
        //rotate by redirectionManager
        overallInjectedRotation = 0;
        
        //rotate by simulatedWalker
        requiredRotateAngle = 180;

        //rotate clockwise by default
        SetHUD(1);
    }

    public override void InjectResetting()
    {
        if (!RDWPredictionMath.TryGetResetInjection(overallInjectedRotation, requiredRotateAngle,
            redirectionManager.deltaDir, out float rotation, out bool complete))
            return;

        InjectRotation(rotation);
        overallInjectedRotation += rotation;
        if (complete)
            redirectionManager.OnResetEnd();
    }


    //end reset
    public override void EndReset()
    {

        DestroyHUD();
    }    
    public override void SimulatedWalkerUpdate()
    {
        float rotation = RDWPredictionMath.ResetWalkerRotation(ref requiredRotateAngle,
            redirectionManager.GetDeltaTime(), redirectionManager.globalConfiguration.rotationSpeed);
        redirectionManager.simulatedWalker.RotateInPlace(rotation);
    }

}

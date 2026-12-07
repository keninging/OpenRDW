//A general reactive algorithm for redirected walking using artificial potential functions
//http://www.jeraldthomas.com/files/thomas2019general.pdf

using UnityEngine;
using System.Collections.Generic;

public class ThomasAPF_Redirector : APF_Redirector
{
    public override void InjectRedirection()
    {
        var obstaclePolygons = redirectionManager.globalConfiguration.obstaclePolygons;
        var trackingSpacePoints = redirectionManager.globalConfiguration.trackingSpacePoints;

        //get repulsive force and negative gradient
        GetRepulsiveForceAndNegativeGradient(obstaclePolygons, trackingSpacePoints, out float rf, out Vector2 ng);
        ApplyRedirectionByNegativeGradient(ng);
    }
    
    public void GetRepulsiveForceAndNegativeGradient(List<List<Vector2>> obstaclePolygons, List<Vector2> trackingSpacePoints, out float rf, out Vector2 ng) {
        var currPosReal = Utilities.FlattenedPos2D(redirectionManager.currPosReal);
        rf = 0f;
        ng = Vector2.zero;
        RDWPredictionMath.AddBoundaryRepulsion(currPosReal, trackingSpacePoints, ref rf, ref ng);
        foreach (var obstacle in obstaclePolygons)
            RDWPredictionMath.AddObstacleRepulsion(currPosReal, obstacle, ref rf, ref ng);

        //consider avatar as point obstacles
        foreach (var user in redirectionManager.globalConfiguration.redirectedAvatars) {
            var uId = user.GetComponent<MovementManager>().avatarId;
            //ignore self
            if (uId == redirectionManager.movementManager.avatarId)
                continue;
            var nearestPos = user.GetComponent<RedirectionManager>().currPosReal;
            RDWPredictionMath.AddRepulsion(currPosReal, Utilities.FlattenedPos2D(nearestPos), ref rf, ref ng);
        }
        ng = ng.normalized;
        UpdateTotalForcePointer(ng);
    }

    //apply redirection by negtive gradient
    public void ApplyRedirectionByNegativeGradient(Vector2 ng) {
        GlobalConfiguration configuration = redirectionManager.globalConfiguration;
        RDWPredictionMath.GetThomasInjections(ng, redirectionManager.currDirReal, redirectionManager.deltaPos,
            redirectionManager.deltaDir, redirectionManager.GetDeltaTime(), configuration.MIN_TRANS_GAIN,
            configuration.MIN_ROT_GAIN, configuration.MAX_ROT_GAIN, configuration.CURVATURE_RADIUS,
            out Vector3 translation, out float rotation, out bool usesRotationGain);
        InjectTranslation(translation);
        if (usesRotationGain)
            InjectRotation(rotation);
        else
            InjectCurvature(rotation);
    }
}

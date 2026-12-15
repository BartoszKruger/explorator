using UnityEngine;

namespace Explorator.CharacterVisuals
{
    /// <summary>
    /// Result of an analytical 2-Bone IK solve (zero heap allocation, NaN-guarded).
    /// </summary>
    public readonly struct TwoBoneIkSolution
    {
        public readonly Vector3 MidJointWorldPosition;
        public readonly Vector3 EndEffectorWorldPosition;
        public readonly Vector3 UpperLimbDirection;
        public readonly Vector3 LowerLimbDirection;

        public TwoBoneIkSolution(
            Vector3 midJointWorldPosition,
            Vector3 endEffectorWorldPosition,
            Vector3 upperLimbDirection,
            Vector3 lowerLimbDirection)
        {
            MidJointWorldPosition = midJointWorldPosition;
            EndEffectorWorldPosition = endEffectorWorldPosition;
            UpperLimbDirection = upperLimbDirection;
            LowerLimbDirection = lowerLimbDirection;
        }
    }

    /// <summary>
    /// Zero-allocation analytical Law-of-Cosines 2-Bone Inverse Kinematics solver
    /// used for Hand IK (wall lips, vertical/overhead pipes, ledges, First Aid bandaging)
    /// and Foot IK (vertical pipe bracing, wall mantle step-up, co-op boost).
    /// </summary>
    public static class TwoBoneIkSolver
    {
        public static TwoBoneIkSolution Solve(
            Vector3 rootPos,
            Vector3 targetPos,
            Vector3 poleWorldDirection,
            float upperLength,
            float lowerLength)
        {
            float l1 = Mathf.Max(0.05f, upperLength);
            float l2 = Mathf.Max(0.05f, lowerLength);

            Vector3 toTarget = targetPos - rootPos;
            float rawDist = toTarget.magnitude;
            float minReach = Mathf.Abs(l1 - l2) + 0.01f;
            float maxReach = (l1 + l2) - 0.005f;
            float clampedDist = Mathf.Clamp(rawDist, minReach, maxReach);

            Vector3 dir = rawDist > 0.0001f ? (toTarget / rawDist) : Vector3.down;
            Vector3 clampedEnd = rootPos + dir * clampedDist;

            // Construct orthonormal bend plane from target direction and pole hint
            Vector3 pole = poleWorldDirection.sqrMagnitude > 0.0001f ? poleWorldDirection.normalized : Vector3.forward;
            Vector3 bendPlaneNormal = Vector3.Cross(dir, pole);
            if (bendPlaneNormal.sqrMagnitude <= 0.0001f)
            {
                Vector3 fallback = Mathf.Abs(Vector3.Dot(dir, Vector3.up)) < 0.9f ? Vector3.up : Vector3.right;
                bendPlaneNormal = Vector3.Cross(dir, fallback);
            }
            bendPlaneNormal.Normalize();

            Vector3 bendAxis = Vector3.Cross(bendPlaneNormal, dir).normalized;

            // Law of cosines for interior angle at root joint
            float cosAngle = ((l1 * l1) + (clampedDist * clampedDist) - (l2 * l2)) / (2f * l1 * clampedDist);
            cosAngle = Mathf.Clamp(cosAngle, -1f, 1f);
            float sinAngle = Mathf.Sqrt(Mathf.Max(0f, 1f - cosAngle * cosAngle));

            Vector3 midPos = rootPos + (dir * (l1 * cosAngle)) + (bendAxis * (l1 * sinAngle));
            Vector3 upperDir = (midPos - rootPos).normalized;
            Vector3 lowerDir = (clampedEnd - midPos).normalized;

            return new TwoBoneIkSolution(midPos, clampedEnd, upperDir, lowerDir);
        }

        /// <summary>
        /// Orients a bone transform whose local -Y axis points down the limb segment along <paramref name="limbDirection"/>.
        /// </summary>
        public static Quaternion AlignDownAxis(Vector3 limbDirection, Vector3 referenceForward)
        {
            Vector3 down = limbDirection.sqrMagnitude > 0.0001f ? limbDirection.normalized : Vector3.down;
            Vector3 up = -down;

            Vector3 fwd = referenceForward - up * Vector3.Dot(referenceForward, up);
            if (fwd.sqrMagnitude <= 0.0001f)
            {
                Vector3 fallback = Mathf.Abs(up.y) < 0.9f ? Vector3.up : Vector3.forward;
                fwd = fallback - up * Vector3.Dot(fallback, up);
            }
            fwd.Normalize();

            return Quaternion.LookRotation(fwd, up);
        }
    }
}

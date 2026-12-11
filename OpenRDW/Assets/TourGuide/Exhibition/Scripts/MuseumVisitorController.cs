using UnityEngine;

namespace DigitalMuseum.Exhibition
{
    [DisallowMultipleComponent]
    public sealed class MuseumVisitorController : MonoBehaviour
    {
        [SerializeField] private float moveSpeed = 2.2f;
        [SerializeField] private float runSpeed = 4.0f;
        [SerializeField] private float lookSensitivity = 2.0f;

        private float yaw;
        private float pitch;

        private void Start()
        {
            Vector3 angles = transform.eulerAngles;
            yaw = angles.y;
            pitch = NormalizeAngle(angles.x);
        }

        private void Update()
        {
            if (Input.GetMouseButton(1))
            {
                yaw += Input.GetAxisRaw("Mouse X") * lookSensitivity;
                pitch -= Input.GetAxisRaw("Mouse Y") * lookSensitivity;
                pitch = Mathf.Clamp(pitch, -80f, 80f);
                transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
            }

            float horizontal = 0f;
            float vertical = 0f;

            if (Input.GetKey(KeyCode.A))
                horizontal -= 1f;
            if (Input.GetKey(KeyCode.D))
                horizontal += 1f;
            if (Input.GetKey(KeyCode.S))
                vertical -= 1f;
            if (Input.GetKey(KeyCode.W))
                vertical += 1f;

            Vector3 direction = transform.right * horizontal + transform.forward * vertical;
            direction.y = 0f;
            if (direction.sqrMagnitude > 0.001f)
            {
                float speed = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)
                    ? runSpeed
                    : moveSpeed;
                transform.position += direction.normalized * speed * Time.deltaTime;
            }
        }

        private static float NormalizeAngle(float angle)
        {
            return angle > 180f ? angle - 360f : angle;
        }
    }
}


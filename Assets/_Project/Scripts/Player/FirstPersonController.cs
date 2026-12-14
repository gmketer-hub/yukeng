using SimLife.World.Streaming;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SimLife.Player
{
    /// <summary>
    /// Controlador em primeira pessoa para o terreno suave: anda com CharacterController, corre,
    /// pula e alterna para modo voo (F). O cursor fica travado; Esc solta e clique trava de novo.
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    public class FirstPersonController : MonoBehaviour
    {
        public SmoothWorldStream world;
        public Transform cameraTransform;

        public float walkSpeed = 6f;
        public float sprintSpeed = 9.5f;
        public float jumpHeight = 1.4f;
        public float gravity = 24f;
        public float flySpeed = 16f;
        public float flyBoostMultiplier = 2.6f;
        public float lookSensitivity = 0.12f;
        public float spawnClearance = 2.2f;
        public float maxSpawnSearchRadius = 72f;
        public float killY = -15f;

        public bool FlyMode { get; private set; }
        public bool CursorLocked => Cursor.lockState == CursorLockMode.Locked;

        private CharacterController _controller;
        private float _yaw;
        private float _pitch;
        private float _verticalVelocity;

        private void Awake()
        {
            _controller = GetComponent<CharacterController>();
            if (cameraTransform == null)
            {
                Camera child = GetComponentInChildren<Camera>();
                if (child != null)
                {
                    cameraTransform = child.transform;
                }
            }
        }

        private void Start()
        {
            _yaw = transform.eulerAngles.y;
            SnapToGround();
            LockCursor(true);
        }

        private void OnDisable()
        {
            LockCursor(false);
        }

        private void Update()
        {
            Keyboard keyboard = Keyboard.current;
            Mouse mouse = Mouse.current;
            if (keyboard == null || mouse == null)
            {
                return;
            }

            if (keyboard.escapeKey.wasPressedThisFrame)
            {
                LockCursor(false);
            }
            else if (!CursorLocked && mouse.leftButton.wasPressedThisFrame)
            {
                LockCursor(true);
            }

            if (CursorLocked)
            {
                Vector2 delta = mouse.delta.ReadValue();
                _yaw += delta.x * lookSensitivity;
                _pitch = Mathf.Clamp(_pitch - delta.y * lookSensitivity, -88f, 88f);
            }

            transform.rotation = Quaternion.Euler(0f, _yaw, 0f);
            if (cameraTransform != null)
            {
                cameraTransform.localRotation = Quaternion.Euler(_pitch, 0f, 0f);
            }

            if (keyboard.fKey.wasPressedThisFrame)
            {
                FlyMode = !FlyMode;
                _verticalVelocity = 0f;
            }

            Vector2 move = Vector2.zero;
            if (keyboard.wKey.isPressed) move.y += 1f;
            if (keyboard.sKey.isPressed) move.y -= 1f;
            if (keyboard.dKey.isPressed) move.x += 1f;
            if (keyboard.aKey.isPressed) move.x -= 1f;
            if (move.sqrMagnitude > 1f)
            {
                move.Normalize();
            }

            bool boost = keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed;
            Vector3 velocity;
            Quaternion yawRotation = Quaternion.Euler(0f, _yaw, 0f);

            if (FlyMode)
            {
                float up = (keyboard.spaceKey.isPressed ? 1f : 0f) -
                    ((keyboard.leftCtrlKey.isPressed || keyboard.cKey.isPressed) ? 1f : 0f);
                Vector3 forward = Quaternion.Euler(_pitch, _yaw, 0f) * Vector3.forward;
                Vector3 right = yawRotation * Vector3.right;
                Vector3 direction = forward * move.y + right * move.x + Vector3.up * up;
                if (direction.sqrMagnitude > 1f)
                {
                    direction.Normalize();
                }

                velocity = direction * (flySpeed * (boost ? flyBoostMultiplier : 1f));
            }
            else
            {
                float speed = boost ? sprintSpeed : walkSpeed;
                Vector3 horizontal = (yawRotation * Vector3.forward * move.y + yawRotation * Vector3.right * move.x) * speed;

                if (_controller.isGrounded)
                {
                    _verticalVelocity = -2f;
                    if (keyboard.spaceKey.wasPressedThisFrame)
                    {
                        _verticalVelocity = Mathf.Sqrt(2f * gravity * jumpHeight);
                    }
                }
                else
                {
                    _verticalVelocity -= gravity * Time.deltaTime;
                }

                velocity = horizontal + Vector3.up * _verticalVelocity;
            }

            _controller.Move(velocity * Time.deltaTime);

            if (transform.position.y < killY)
            {
                SnapToGround();
            }
        }

        private void SnapToGround()
        {
            Vector3 position = transform.position;
            if (world != null)
            {
                int centerX = Mathf.FloorToInt(position.x);
                int centerZ = Mathf.FloorToInt(position.z);
                int seaLevel = world.config != null ? world.config.seaLevel : 40;
                float bestHeight = world.SurfaceHeight(centerX, centerZ);
                float chosenHeight = bestHeight;
                bool foundDry = false;

                for (int radius = 0; radius <= maxSpawnSearchRadius && !foundDry; radius += 4)
                {
                    int steps = radius == 0 ? 1 : 12;
                    for (int i = 0; i < steps; i++)
                    {
                        float angle = (i / (float)steps) * Mathf.PI * 2f;
                        int x = centerX + Mathf.RoundToInt(Mathf.Cos(angle) * radius);
                        int z = centerZ + Mathf.RoundToInt(Mathf.Sin(angle) * radius);
                        float ground = world.SurfaceHeight(x, z);
                        if (ground > bestHeight)
                        {
                            bestHeight = ground;
                        }

                        if (ground >= seaLevel + 1.5f)
                        {
                            chosenHeight = ground;
                            position.x = x + 0.5f;
                            position.z = z + 0.5f;
                            foundDry = true;
                            break;
                        }
                    }
                }

                if (!foundDry)
                {
                    chosenHeight = bestHeight;
                }

                position.y = chosenHeight + spawnClearance;
            }
            else if (position.y < killY)
            {
                position.y = 90f;
            }

            bool wasEnabled = _controller != null && _controller.enabled;
            if (wasEnabled)
            {
                _controller.enabled = false;
            }
            transform.position = position;
            if (wasEnabled)
            {
                _controller.enabled = true;
            }
            _verticalVelocity = 0f;
        }

        private static void LockCursor(bool locked)
        {
            Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !locked;
        }
    }
}

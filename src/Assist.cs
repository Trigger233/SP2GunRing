using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Bullets;
using Assets.Scripts.Flight.UI.Targeting;
using Assets.Scripts.Multiplayer.FlightObjects.Damage;

namespace SP2GunRing
{
    public partial class GunRingPlugin
    {
        static float _assistToggleMsgUntil;
        static GUIStyle _assistToggleStyle;
        int _lastFireKey;           // 1=FireGuns(Space), 2=FireWeapons(Alt)
        bool _prevFireGuns;
        bool _prevFireWeapons;

        internal static void CheckAssistHotkey()
        {
            if (_banned || CAssistToggleKey == null) return;
            try
            {
                KeyboardShortcut key = CAssistToggleKey.Value;
                if (key.MainKey == KeyCode.None) return;
                if (Input.GetKeyDown(key.MainKey))
                {
                    CAssistEnabled.Value = !CAssistEnabled.Value;
                    _assistToggleMsgUntil = Time.unscaledTime + 1.6f;
                }
            }
            catch { }
        }

        internal static void DrawAssistToggleMsg()
        {
            if (Instance == null || Time.unscaledTime >= _assistToggleMsgUntil) return;
            if (Event.current != null && Event.current.type != EventType.Repaint) return;
            if (_assistToggleStyle == null)
            {
                _assistToggleStyle = new GUIStyle(GUI.skin.label);
                _assistToggleStyle.alignment = TextAnchor.MiddleCenter;
                _assistToggleStyle.fontSize = 24;
                _assistToggleStyle.fontStyle = FontStyle.Bold;
                _assistToggleStyle.normal.textColor = Color.white;
            }
            string msg = "辅助瞄准：" + (CAssistEnabled.Value ? "开" : "关");
            GUI.Label(new Rect(Screen.width * 0.3f, Screen.height * 0.18f, Screen.width * 0.4f, 60f), msg, _assistToggleStyle);
        }

        void LateUpdate()
        {
            UpdateFireSpin();

            if (!_on || !CAssistEnabled.Value || _banned || !AimingModeOn() || _craft == null || !HasTarget)
            {
                _lastAssistYaw = _lastAssistPitch = 0f;
                _lastAssistRollErr = 0f;
                _assistIntYaw = _assistIntPitch = 0f;
                _lastAssistRoll = 9999f;
                return;
            }
            try
            {
                if (!_craft.IsPrimaryLocalPlayer) return;
                float gate = Mathf.Clamp(CToggleAssist.Value, 0f, 45f);
                if (gate <= 0f)
                {
                    _lastAssistYaw = _lastAssistPitch = 0f;
                    _lastAssistRollErr = 0f;
                    _assistIntYaw = _assistIntPitch = 0f;
                    _lastAssistRoll = 9999f;
                    return;
                }
                AircraftControls ctl = _craft.Controls;
                if (ctl == null) return;

                // FireGuns(空格)=机枪，FireWeapons(Alt)=其他武器（这里用于炮）。
                // 记录“最后按下”的键，用于 Mode=0 总是开启时决定辅助哪一路。
                bool fireGuns = ctl.FireGuns;
                bool fireWeapons = ctl.FireWeapons;
                if (fireGuns && !_prevFireGuns) _lastFireKey = 1;
                if (fireWeapons && !_prevFireWeapons && !fireGuns) _lastFireKey = 2;
                _prevFireGuns = fireGuns;
                _prevFireWeapons = fireWeapons;

                bool useCannon = false;
                if (CAssistMode.Value == 1)
                {
                    // 按住模式：机枪优先；否则只有按住 FireWeapons 且当前确实有炮才用炮。
                    if (fireGuns) useCannon = false;
                    else if (fireWeapons && _cannon != null) useCannon = true;
                    else
                    {
                        _lastAssistYaw = _lastAssistPitch = 0f;
                        _lastAssistRollErr = 0f;
                        _assistIntYaw = _assistIntPitch = 0f;
                        _lastAssistRoll = 9999f;
                        return;
                    }
                }
                else
                {
                    // 总是开启：默认机枪；最后按 Alt 且当前有炮时切炮。
                    useCannon = _lastFireKey == 2 && _cannon != null;
                }

                Vector3 desiredWorld;
                Vector3 currentWorld;
                float assistAngle;
                if (useCannon)
                {
                    Vector3 cp0, cdir, cown, cg;
                    float cspeed;
                    if (!CannonShot(out cp0, out cdir, out cown, out cspeed, out cg)) return;
                    float ct; Vector3 cAim;
                    if (!SolveCannonIntercept(cp0, cown, cg, cspeed, TargetPos, TargetVel, _cannonLife, out ct, out cAim)) return;
                    desiredWorld = cAim;
                    currentWorld = cdir;
                    assistAngle = Vector3.Angle(cdir, cAim);
                }
                else
                {
                    Vector3 toLead = _lead - MuzzlePos();
                    if (toLead.sqrMagnitude < 1f) return;
                    desiredWorld = toLead.normalized;
                    currentWorld = AimDir();
                    assistAngle = _angleToLead;
                }
                if (assistAngle > gate)
                {
                    _lastAssistYaw = _lastAssistPitch = 0f;
                    _lastAssistRollErr = 0f;
                    _assistIntYaw = _assistIntPitch = 0f;
                    _lastAssistRoll = 9999f;
                    return;
                }

                Vector3 leadLocal = CraftXform().InverseTransformDirection(desiredWorld).normalized;
                Vector3 gunLocal = CraftXform().InverseTransformDirection(currentWorld).normalized;

                // 飞机坐标系：x=右，y=上，z=前。
                // 机枪/炮可能有机体安装偏角，所以用“实际炮口方向”与“预瞄方向”的差，
                // 而不是默认枪口=机头；这样辅助会把炮口实际指向拉到预瞄点。
                float gunYaw = Mathf.Atan2(gunLocal.x, gunLocal.z);
                float gunPitch = -Mathf.Atan2(gunLocal.y, Mathf.Sqrt(gunLocal.x * gunLocal.x + gunLocal.z * gunLocal.z));
                float leadYaw = Mathf.Atan2(leadLocal.x, leadLocal.z);
                float leadPitch = -Mathf.Atan2(leadLocal.y, Mathf.Sqrt(leadLocal.x * leadLocal.x + leadLocal.z * leadLocal.z));
                float yawErr;
                float pitchErr;

                // 无偏置的枪继续走原来的 yaw/pitch 差值，已验证过。
                // 有偏置时，直接减 yaw/pitch 会把两个轴的耦合算错，表现就是抬头/低头。
                // 用枪到预瞄点的三维旋转轴在机体坐标系里的分量，得到真正的 yaw/pitch 修正。
                float gunOffset = Vector3.Angle(CraftXform().forward, currentWorld);
                if (gunOffset > 0.25f)
                {
                    Vector3 rot = Vector3.Cross(gunLocal, leadLocal);
                    float dot = Mathf.Clamp(Vector3.Dot(gunLocal, leadLocal), -1f, 1f);
                    yawErr = Mathf.Atan2(rot.y, dot);
                    pitchErr = Mathf.Atan2(rot.x, dot);
                }
                else
                {
                    yawErr = leadYaw - gunYaw;
                    pitchErr = leadPitch - gunPitch;
                }
                float dt = Mathf.Max(0.001f, Time.deltaTime);
                float yawD = (yawErr - _lastAssistYaw) / dt;
                float pitchD = (pitchErr - _lastAssistPitch) / dt;
                _lastAssistYaw = yawErr;
                _lastAssistPitch = pitchErr;

                // 滚转时把积分向量从旧机体坐标转到新机体坐标，否则会沿旧轴推杆
                float rollNow = CraftRollDeg();
                if (_lastAssistRoll > 9998f) _lastAssistRoll = rollNow;
                else
                {
                    float dRoll = Mathf.DeltaAngle(_lastAssistRoll, rollNow);
                    if (Mathf.Abs(dRoll) > 0.001f && Mathf.Abs(dRoll) < 45f)
                    {
                        float rad = -dRoll * Mathf.Deg2Rad;
                        float cs = Mathf.Cos(rad);
                        float sn = Mathf.Sin(rad);
                        float ny = _assistIntYaw * cs - _assistIntPitch * sn;
                        float np = _assistIntYaw * sn + _assistIntPitch * cs;
                        _assistIntYaw = ny;
                        _assistIntPitch = np;
                    }
                    _lastAssistRoll = rollNow;
                }

                // 积分器：I 值改变时由 SettingChanged 清空；输出限制在 [-1,1]
                float yawI = CAssistYawI.Value;
                if (yawI > 0.0001f)
                {
                    float lim = 1f / yawI;
                    _assistIntYaw = Mathf.Clamp(_assistIntYaw + yawErr * dt, -lim, lim);
                }
                float pitchI = CAssistPitchI.Value;
                if (pitchI > 0.0001f)
                {
                    float lim = 1f / pitchI;
                    _assistIntPitch = Mathf.Clamp(_assistIntPitch + pitchErr * dt, -lim, lim);
                }

                float iy = yawI > 0.0001f ? Mathf.Clamp(yawI * _assistIntYaw, -1f, 1f) : 0f;
                float ip = pitchI > 0.0001f ? Mathf.Clamp(pitchI * _assistIntPitch, -1f, 1f) : 0f;
                float ay = Mathf.Clamp(CAssistYawP.Value * yawErr + CAssistYawD.Value * yawD + iy, -1f, 1f);
                float ap = Mathf.Clamp(CAssistPitchP.Value * pitchErr + CAssistPitchD.Value * pitchD + ip, -1f, 1f);
                // 滚转辅助：只做 PD，不加积分器；用水平瞄准误差作为滚转误差，向目标方向压坡度
                float rollErr = yawErr;
                float rollD = (rollErr - _lastAssistRollErr) / dt;
                _lastAssistRollErr = rollErr;
                float ar = Mathf.Clamp(CAssistRollP.Value * rollErr + CAssistRollD.Value * rollD, -1f, 1f);
                // 灵敏度缩放：clamp01((IAS/TAS) / max(IAS,100)^2 * k)，k=SpeedRef^2。
                // SpeedRef 默认 200m/s，所以 IAS=TAS=200 时缩放=1；速度越高辅助越弱。
                if (CAssistSpeedScale.Value)
                {
                    try
                    {
                        float ias = Mathf.Max(0f, CraftFloat(_craft, "IAS"));
                        float tas = Mathf.Max(1f, CraftFloat(_craft, "TAS"));
                        float speed = Mathf.Max(100f, ias);
                        float k = CAssistSpeedRef.Value * CAssistSpeedRef.Value;
                        float speedScale = Mathf.Clamp01((ias / tas) / (speed * speed) * k);
                        ay *= speedScale; ap *= speedScale; ar *= speedScale;
                    }
                    catch { }
                }
                float mix = Mathf.Clamp01(CAssistMix.Value);

                // 混合：在玩家当前输入上叠加，绝对值最终不超过 1
                ctl.Yaw = Mathf.Clamp(ctl.Yaw + ay * mix, -1f, 1f);
                ctl.Pitch = Mathf.Clamp(ctl.Pitch + ap * mix, -1f, 1f);
                ctl.Roll = Mathf.Clamp(ctl.Roll + ar * mix, -1f, 1f);
            }
            catch { }
        }

        void UpdateFireSpin()
        {
            if (!_on || _craft == null)
            {
                _fireSpinAngle = 0f;
                return;
            }
            try
            {
                if (!_craft.IsPrimaryLocalPlayer) return;
                AircraftControls ctl = _craft.Controls;
                if (ctl == null) { _fireSpinAngle = 0f; return; }
                if (CFireSpin.Value && ctl.FireGuns)
                    _fireSpinAngle = Mathf.Repeat(_fireSpinAngle + CSpinSpeed.Value * Time.deltaTime, 360f);
                else
                    _fireSpinAngle = 0f;
            }
            catch { _fireSpinAngle = 0f; }
        }

    }
}

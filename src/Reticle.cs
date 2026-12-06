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
        static Texture2D MakeRing(int size, int thickness)
        {
            var t = new Texture2D(size, size, TextureFormat.ARGB32, false);
            float c = (size - 1) * 0.5f, rOut = c, rIn = c - thickness;
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float d = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c));
                    float a = d <= rOut && d >= rIn ? 1f : 0f;
                    if (d > rOut && d < rOut + 1.2f) a = Mathf.Clamp(rOut + 1.2f - d, 0f, 1f) * 0.7f;
                    t.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                }
            t.filterMode = FilterMode.Bilinear;
            t.Apply();
            return t;
        }

        static string StyleName()
        {
            switch (CStyle.Value)
            {
                case 1: return "FourTick";
                case 2: return "DashedRing";
                case 3: return "Ring";
                case 4: return "TenTick";
                case 5: return "AceRing";
                default: return "SixTick";
            }
        }

        static Texture2D Reticle(string style, int size)
        {
            string key = style + ":" + size + ":" + CRingThickness.Value.ToString("0.00") + ":" + (CRingFXAA.Value ? "aa" : "raw");
            Texture2D cached;
            if (_texCache.TryGetValue(key, out cached)) return cached;
            int s = Mathf.Max(16, size | 1);
            int work = (style == "AceRing" && CRingFXAA.Value) ? s * 8 : s;
            var t = new Texture2D(work, work, TextureFormat.ARGB32, false);
            float c = (work - 1) * 0.5f;
            if (style == "Vector")
            {
                // 速度矢量符号（第二张图）：小圆环 + 贯穿水平线 + 圆环上方向上的短竖线
                float rOut2 = s * 0.20f, th = Mathf.Max(1.4f, s * 0.055f);
                float rIn2 = rOut2 - th;
                float vTop = rOut2 + s * 0.16f;
                for (int y = 0; y < s; y++)
                    for (int x = 0; x < s; x++)
                    {
                        float dx = x - c, dy = y - c;
                        float d = Mathf.Sqrt(dx * dx + dy * dy);
                        bool a = false;
                        if (d <= rOut2 && d >= rIn2) a = true;                    // 小圆环
                        // 水平长线只画在圆环外侧，不穿过圆环
                        if (Mathf.Abs(dy) <= th * 0.5f && d > rOut2 + 0.0f) a = true;
                        if (Mathf.Abs(dx) <= th * 0.5f && dy >= rOut2 && dy <= vTop) a = true; // 上方短竖线
                        t.SetPixel(x, y, new Color(1f, 1f, 1f, a ? 1f : 0f));
                    }
            }
            else if (style == "Ring")
            {
                float rOut = c, rIn = c - Mathf.Max(1.6f, s * 0.07f);
                for (int y = 0; y < s; y++)
                    for (int x = 0; x < s; x++)
                    {
                        float d = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c));
                        float a = (d <= rOut && d >= rIn) ? 1f : 0f;
                        t.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                    }
            }
            else if (style == "FourTick")
            {
                // 4 条线围着一个点（0/90/180/270）
                float dot2 = Mathf.Max(1.2f, s * 0.038f);
                float rIn2 = s * 0.22f, rOut2 = c * 0.94f;
                float hw = Mathf.Max(0.75f, s * 0.022f);
                for (int y = 0; y < s; y++)
                    for (int x = 0; x < s; x++)
                    {
                        float dx = x - c, dy = y - c;
                        float dist = Mathf.Sqrt(dx * dx + dy * dy);
                        float a = 0f;
                        if (dist <= dot2) a = 1f;
                        else if (dist >= rIn2 && dist <= rOut2)
                        {
                            if (Mathf.Abs(dy) <= hw || Mathf.Abs(dx) <= hw) a = 1f;
                        }
                        t.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                    }
            }
            else if (style == "DashedRing")
            {
                // ◌ 虚线圆环（无中心点）
                float rr = c * 0.82f, th = Mathf.Max(1.1f, s * 0.045f);
                for (int y = 0; y < s; y++)
                    for (int x = 0; x < s; x++)
                    {
                        float dx = x - c, dy = y - c;
                        float dist = Mathf.Sqrt(dx * dx + dy * dy);
                        float a = 0f;
                        if (Mathf.Abs(dist - rr) <= th)
                        {
                            float ang = Mathf.Atan2(dy, dx) * Mathf.Rad2Deg;
                            if (ang < 0f) ang += 360f;
                            if ((ang % 24f) < 15f) a = 1f;   // 每 24° 一段、留 9° 缺口
                        }
                        t.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                    }
            }
            else if (style == "TenTick")
            {
                // 中心点 + 10 根线（每 36° 一根），中间留空
                float dot10 = Mathf.Max(1.2f, s * 0.038f);
                float rIn10 = s * 0.22f, rOut10 = c * 0.94f;
                float halfW10 = Mathf.Max(0.7f, s * 0.019f);
                for (int y = 0; y < s; y++)
                    for (int x = 0; x < s; x++)
                    {
                        float dx = x - c, dy = y - c;
                        float dist = Mathf.Sqrt(dx * dx + dy * dy);
                        float a = 0f;
                        if (dist <= dot10) a = 1f;
                        else if (dist >= rIn10 && dist <= rOut10)
                        {
                            for (int k = 0; k < 10; k++)
                            {
                                float ang = k * Mathf.PI / 5f;
                                float px = Mathf.Cos(ang), py = Mathf.Sin(ang);
                                float along = dx * px + dy * py;
                                float across = Mathf.Abs(-dx * py + dy * px);
                                if (along > 0f && across <= halfW10) { a = 1f; break; }
                            }
                        }
                        t.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                    }
            }
            else if (style == "AceRing")
            {
                // 皇牌空战风格大环：外圈厚环 + 8 个外齿 + 内圈细环，中间留空
                float t1 = Mathf.Max(1.8f, work * 0.035f * Mathf.Clamp(CRingThickness.Value, 0.5f, 4f));
                float rOuter = c * 0.78f;
                float rOuterIn = rOuter - t1;
                float toothIn = c * 0.78f;
                float toothOut = c * 0.95f;
                float toothHalfW = Mathf.Max(2.2f, work * 0.040f);
                for (int y = 0; y < work; y++)
                    for (int x = 0; x < work; x++)
                    {
                        float dx = x - c, dy = y - c;
                        float dist = Mathf.Sqrt(dx * dx + dy * dy);
                        float a = 0f;
                        if (dist >= rOuterIn && dist <= rOuter) a = 1f;
                        else if (dist >= toothIn && dist <= toothOut)
                        {
                            for (int k = 0; k < 8; k++)
                            {
                                float ang = k * Mathf.PI / 4f;
                                float px = Mathf.Cos(ang), py = Mathf.Sin(ang);
                                float across = Mathf.Abs(-dx * py + dy * px);
                                if (across <= toothHalfW) { a = 1f; break; }
                            }
                        }
                        // 中心很小的十字，约整张纹理的 10%
                        float crossHalf = work * 0.05f;
                        float crossTh = Mathf.Max(1f, work * 0.015f);
                        if ((Mathf.Abs(dx) <= crossTh && Mathf.Abs(dy) <= crossHalf) ||
                            (Mathf.Abs(dy) <= crossTh && Mathf.Abs(dx) <= crossHalf)) a = 1f;
                        t.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                    }
            }
            else
            {
                // SixTick: 中心点 + 6 根线（0/60/120/180/240/300 度），中间留空
                float dot = Mathf.Max(1.2f, s * 0.038f);
                float rIn = s * 0.22f, rOut = c * 0.94f;
                float halfW = Mathf.Max(0.7f, s * 0.020f);
                for (int y = 0; y < s; y++)
                    for (int x = 0; x < s; x++)
                    {
                        float dx = x - c, dy = y - c;
                        float dist = Mathf.Sqrt(dx * dx + dy * dy);
                        float a = 0f;
                        if (dist <= dot) a = 1f;
                        else if (dist >= rIn && dist <= rOut)
                        {
                            for (int k = 0; k < 6; k++)
                            {
                                float ang = k * Mathf.PI / 3f;
                                float px = Mathf.Cos(ang), py = Mathf.Sin(ang);
                                float along = dx * px + dy * py;
                                float across = Mathf.Abs(-dx * py + dy * px);
                                if (along > 0f && across <= halfW) { a = 1f; break; }
                            }
                        }
                        t.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                    }
            }
            t.filterMode = FilterMode.Bilinear;
            t.Apply();
            _texCache[key] = t;
            return t;
        }

        void DrawVelocityVector(Camera cam)
        {
            if (!CVelocityVector.Value || cam == null || _craft == null) return;
            if (Event.current != null && Event.current.type != EventType.Repaint) return;
            Vector3 v = OwnVelocity();
            if (v.sqrMagnitude < 25f) return;
            Vector3 sp = cam.WorldToScreenPoint(CraftPos() + v.normalized * 1000f);
            if (sp.z <= 0f) return;
            int px = Mathf.Max(16, CVelocityVectorPx.Value);
            float x = sp.x - px * 0.5f;
            float y = Screen.height - sp.y - px * 0.5f;
            if (x < -px || y < -px || x > Screen.width || y > Screen.height) return;
            Color old = GUI.color;
            GUI.color = new Color(
                Mathf.Clamp01(CVelocityVectorR.Value / 255f),
                Mathf.Clamp01(CVelocityVectorG.Value / 255f),
                Mathf.Clamp01(CVelocityVectorB.Value / 255f),
                Mathf.Clamp01(CAlpha.Value / 255f));
            Matrix4x4 mtx = GUI.matrix;
            if (CVelocityVectorRoll.Value)
                GUIUtility.RotateAroundPivot(CraftRollDeg() - CameraRollDeg(cam), new Vector2(sp.x, Screen.height - sp.y));
            GUI.DrawTexture(new Rect(x, y, px, px), Reticle("Vector", px));
            GUI.matrix = mtx;
            GUI.color = old;
        }

        void DrawAceTimeArc(float cx, float cy, float radius, float ratio, float thickness)
        {
            if (ratio <= 0.001f) return;
            int segs = Mathf.Clamp(Mathf.CeilToInt(ratio * 140f), 2, 180);
            float sweep = ratio * 360f;
            for (int i = 0; i <= segs; i++)
            {
                float ang = (-90f + sweep * i / segs) * Mathf.Deg2Rad;
                float px = cx + Mathf.Cos(ang) * radius;
                float py = cy + Mathf.Sin(ang) * radius;
                GUI.DrawTexture(new Rect(px - thickness * 0.5f, py - thickness * 0.5f, thickness, thickness), Texture2D.whiteTexture);
            }
        }

    }
}

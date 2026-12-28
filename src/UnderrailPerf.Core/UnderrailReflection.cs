/*
    Copyright (C) 2026 alexhcx

    This program is free software: you can redistribute it and/or modify
    it under the terms of the GNU General Public License as published by
    the Free Software Foundation, either version 3 of the License, or
    (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program.  If not, see <https://www.gnu.org/licenses/>.

    Contact: ale.df.hc@gmail.com
*/
using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;

namespace UnderrailPerf.Core
{
    /// <summary>
    /// Version-resilient structural reflection for Underrail's obfuscated XNA 4.0 engine.
    /// Discovers key types, fields, and methods by inheritance & XNA type signatures
    /// (verified against underrail.exe via Ghidra MCP).
    /// </summary>
    public sealed class UnderrailReflection
    {
        public Assembly GameAssembly { get; private set; }

        // Main Game classes: enu (concrete sealed) : tb (base Game) : Microsoft.Xna.Framework.Game
        public Type ConcreteGameType { get; private set; }
        public Type BaseGameType { get; private set; }
        public FieldInfo GraphicsDeviceManagerField { get; private set; }
        public MethodInfo GameInitializeMethod { get; private set; }
        public MethodInfo GameUpdateMethod { get; private set; }
        public MethodInfo GameDrawMethod { get; private set; }

        // Custom ContentManager (ewl : ContentManager)
        public Type CustomContentManagerType { get; private set; }

        // Custom Generic SpriteBatch: TimelapseVertigo.Materialization.Batching.UrGenericSpriteBatchBase`2
        public Type GenericSpriteBatchDef { get; private set; }
        public List<Type> ConcreteSpriteBatchTypes { get; private set; }

        // Camera Scroll Settings (dnx) & Playfield Scroll Tick (a7m::0x06000ce9)
        public Type ScrollSettingsType { get; private set; }
        public FieldInfo ScrollSpeedFloatField { get; private set; }
        public Type PlayfieldScrollOwnerType { get; private set; }
        public FieldInfo PlayfieldScrollSettingsField { get; private set; }
        public MethodInfo TickCameraScrollMethod { get; private set; }

        // Modern Camera & Zoom reflection (a7m/dnn Playfield + c5m Camera interface)
        public Type CameraInterfaceType { get; private set; }
        public FieldInfo PlayfieldCameraField { get; private set; }
        public MethodInfo CameraGetPositionMethod { get; private set; }
        public MethodInfo CameraSetPositionMethod { get; private set; }
        public MethodInfo CameraGetMinPosMethod { get; private set; }
        public MethodInfo CameraGetMaxPosMethod { get; private set; }
        public MethodInfo CameraGetZoomMethod { get; private set; }
        public MethodInfo CameraSetZoomMethod { get; private set; }
        public MethodInfo CameraSetMinZoomMethod { get; private set; }
        public MethodInfo CameraSetMaxZoomMethod { get; private set; }
        public MethodInfo PlayfieldSyncZoomMethod { get; private set; }
        public MethodInfo PlayfieldRecalcViewportMethod { get; private set; }
        public MethodInfo PlayfieldWorldToScreenMethod { get; private set; }
        public FieldInfo PlayfieldMmbDragBoolField { get; private set; }
        public FieldInfo PlayfieldMmbDragAnchorField { get; private set; }

        // Per-Element UI Scaler reflection (ci3 HUD root, euz UI control base, cp9 draw ctx, e6d frame)
        public Type UiControlBaseType { get; private set; }        // euz
        public Type HudRootType { get; private set; }              // ci3
        public Type UiDrawContextType { get; private set; }        // cp9
        public Type UiFrameType { get; private set; }              // e6d
        public FieldInfo UiFrameMouseField { get; private set; }   // e6d.b (MouseState)
        public MethodInfo UiControlDrawMethod { get; private set; }        // euz.iv(e6d, cp9)
        public MethodInfo UiControlUpdateMethod { get; private set; }      // euz.ag5(e6d)
        public MethodInfo UiControlHitTestMethod { get; private set; }     // euz.a(MouseState) -> euz
        public MethodInfo UiControlVisibleMethod { get; private set; }     // euz.a4() -> bool
        public MethodInfo UiControlEnabledMethod { get; private set; }     // euz.zd() -> bool
        public MethodInfo UiControlLocalPosMethod { get; private set; }    // euz.ah() -> Point
        public MethodInfo UiControlScreenPosMethod { get; private set; }   // euz.at() -> Point
        public MethodInfo UiControlSetPosMethod { get; private set; }      // euz.g(Point)
        public MethodInfo UiControlSizeMethod { get; private set; }        // euz.a3() -> esj
        public Type WindowBaseType { get; private set; }                   // a9t (framed window base)
        public FieldInfo WindowTitleHeightField { get; private set; }      // a9t.i (title bar height px)
        public FieldInfo WindowCloseButtonField { get; private set; }      // a9t.b (doz close button)
        public List<Type> InventoryWindowTypes { get; private set; }       // evh, c15, zj, b6o, eed, dhn, c6a, ax3, ckj, dm1
        public Type DialogWindowType { get; private set; }                 // d49 (NPC dialog window)
        public Type TooltipBoxType { get; private set; }                   // b5j (hover tooltip renderer)
        public MethodInfo TooltipDrawMethod { get; private set; }          // b5j.a(cne, cp9, e6d)
        public FieldInfo TooltipRectField { get; private set; }            // b5j.g (Rectangle screen bounds)
        public FieldInfo UiControlChildrenField { get; private set; }      // euz.p (List<euz>)
        public MethodInfo UiCtxBeginMethod { get; private set; }           // cp9.a(RasterizerState)
        public MethodInfo UiCtxEndMethod { get; private set; }             // cp9.a()
        public FieldInfo UiCtxSpriteBatchField { get; private set; }       // cp9.b (SpriteBatch)
        public FieldInfo UiCtxGraphicsDeviceField { get; private set; }    // cp9.c (GraphicsDevice)
        public FieldInfo UiCtxSortModeField { get; private set; }          // cp9.d (SpriteSortMode)
        public FieldInfo UiCtxBlendStateField { get; private set; }        // cp9.e (BlendState)
        public FieldInfo UiCtxCustomBatchField { get; private set; }       // cp9.g (ob)
        public Type PortraitPanelType { get; private set; }                // dl5
        public FieldInfo HudPlayerPortraitField { get; private set; }      // ci3.g
        public FieldInfo HudTargetPortraitField { get; private set; }      // ci3.h
        public FieldInfo HudSystemMenuField { get; private set; }          // ci3.i
        public FieldInfo HudZoneSecurityField { get; private set; }        // ci3.p
        public FieldInfo HudActionBarField { get; private set; }           // ci3.j
        public FieldInfo HudXpBarField { get; private set; }               // ci3.k
        public FieldInfo HudBeltBarField { get; private set; }             // ci3.l
        public FieldInfo HudCombatLogField { get; private set; }           // ci3.m
        public FieldInfo HudCombatControlsField { get; private set; }      // ci3.o
        public FieldInfo HudPlayfieldField { get; private set; }           // ci3.t
        public List<FieldInfo> HudSmallButtonFields { get; private set; }  // ci3.u..y (doz)

        public UnderrailReflection(Assembly gameAssembly)
        {
            GameAssembly = gameAssembly;
            ConcreteSpriteBatchTypes = new List<Type>();
            HudSmallButtonFields = new List<FieldInfo>();
            InventoryWindowTypes = new List<Type>();
            Discover();
        }

        private void Discover()
        {
            Type[] allTypes;
            try
            {
                allTypes = GameAssembly.GetTypes();
            }
            catch (ReflectionTypeLoadException rtle)
            {
                var list = new List<Type>();
                foreach (Type t in rtle.Types)
                    if (t != null) list.Add(t);
                allTypes = list.ToArray();
            }

            var gameSubclasses = new List<Type>();
            foreach (Type t in allTypes)
            {
                if (typeof(Game).IsAssignableFrom(t) && t != typeof(Game))
                    gameSubclasses.Add(t);

                if (typeof(ContentManager).IsAssignableFrom(t) && t != typeof(ContentManager) && !t.IsAbstract)
                    CustomContentManagerType = t;

                if (t.FullName == "TimelapseVertigo.Materialization.Batching.UrGenericSpriteBatchBase`2")
                    GenericSpriteBatchDef = t;
            }

            // Pick concrete leaf Game subclass (e.g. enu) and its base Game class (e.g. tb)
            foreach (Type t in gameSubclasses)
            {
                if (!t.IsAbstract && t.GetConstructor(Type.EmptyTypes) != null)
                {
                    ConcreteGameType = t;
                    break;
                }
            }
            if (ConcreteGameType == null && gameSubclasses.Count > 0)
                ConcreteGameType = gameSubclasses[0];

            // Walk hierarchy from ConcreteGameType up to Game to locate GraphicsDeviceManager field & overrides
            if (ConcreteGameType != null)
            {
                Type cur = ConcreteGameType;
                while (cur != null && cur != typeof(Game))
                {
                    FieldInfo gdmField = FindFieldByType(cur, typeof(GraphicsDeviceManager));
                    if (gdmField != null)
                    {
                        BaseGameType = cur;
                        GraphicsDeviceManagerField = gdmField;
                    }

                    const BindingFlags bf = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                    if (GameInitializeMethod == null)
                        GameInitializeMethod = cur.GetMethod("Initialize", bf, null, Type.EmptyTypes, null);
                    if (GameUpdateMethod == null)
                        GameUpdateMethod = cur.GetMethod("Update", bf, null, new[] { typeof(GameTime) }, null);
                    if (GameDrawMethod == null)
                        GameDrawMethod = cur.GetMethod("Draw", bf, null, new[] { typeof(GameTime) }, null);

                    cur = cur.BaseType;
                }
            }

            // Discover all concrete subclasses of UrGenericSpriteBatchBase`2 (e.g. drl)
            if (GenericSpriteBatchDef != null)
            {
                foreach (Type t in allTypes)
                {
                    if (t.IsAbstract || t.IsGenericTypeDefinition) continue;
                    Type bt = t.BaseType;
                    if (bt != null && bt.IsGenericType && bt.GetGenericTypeDefinition() == GenericSpriteBatchDef)
                    {
                        ConcreteSpriteBatchTypes.Add(t);
                    }
                }
            }

            // Discover Camera ScrollSettings (dnx), Playfield TickCameraScroll (a7m), Camera (c5m), and HUD UI (ci3/euz/cp9)
            DiscoverCameraScroll(allTypes);
            DiscoverModernCamera(allTypes);
            DiscoverUiHierarchy(allTypes);

            ModLogger.Info(string.Format(
                "Discovery complete: ConcreteGame={0}, BaseGame={1}, GDMField={2}, ContentMgr={3}, BatchDef={4}, ConcreteBatches={5}, ScrollSettings={6}, ScrollTick={7}, Camera={8}, UI={9}",
                ConcreteGameType != null ? ConcreteGameType.FullName : "null",
                BaseGameType != null ? BaseGameType.FullName : "null",
                GraphicsDeviceManagerField != null ? GraphicsDeviceManagerField.Name : "null",
                CustomContentManagerType != null ? CustomContentManagerType.FullName : "null",
                GenericSpriteBatchDef != null ? GenericSpriteBatchDef.Name : "null",
                ConcreteSpriteBatchTypes.Count,
                ScrollSettingsType != null ? ScrollSettingsType.Name : "null",
                TickCameraScrollMethod != null ? (PlayfieldScrollOwnerType.Name + "." + TickCameraScrollMethod.Name) : "null",
                CameraInterfaceType != null ? (CameraInterfaceType.Name + " [Zoom=" + (CameraSetZoomMethod != null) + ",W2S=" + (PlayfieldWorldToScreenMethod != null) + ",Recalc=" + (PlayfieldRecalcViewportMethod != null) + "]") : "null",
                HudRootType != null ? (HudRootType.Name + "/" + (UiControlBaseType != null ? UiControlBaseType.Name : "?") + "/" + (UiDrawContextType != null ? UiDrawContextType.Name : "?")) : "null"));
        }

        private void DiscoverCameraScroll(Type[] allTypes)
        {
            const BindingFlags bfInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

            // 1. Find ScrollSettings class (dnx): parameterless ctor initializes float ScrollSpeed = 0.25f and int Margin = 50
            foreach (Type t in allTypes)
            {
                if (!t.IsClass || t.IsAbstract || t.IsGenericType) continue;
                FieldInfo[] fields = t.GetFields(bfInst);
                if (fields.Length < 4 || fields.Length > 7) continue;

                FieldInfo fFloat = null;
                FieldInfo fInt = null;
                int boolCount = 0;
                int floatCount = 0;
                int intCount = 0;
                foreach (FieldInfo f in fields)
                {
                    if (f.FieldType == typeof(float)) { floatCount++; fFloat = f; }
                    else if (f.FieldType == typeof(int)) { intCount++; fInt = f; }
                    else if (f.FieldType == typeof(bool)) { boolCount++; }
                }

                if (floatCount == 1 && intCount == 1 && boolCount >= 2 && boolCount <= 4)
                {
                    ConstructorInfo ctor = t.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
                    if (ctor == null) continue;
                    try
                    {
                        object inst = ctor.Invoke(null);
                        float spd = (float)fFloat.GetValue(inst);
                        int margin = (int)fInt.GetValue(inst);
                        if (Math.Abs(spd - 0.25f) < 0.001f && margin == 50)
                        {
                            ScrollSettingsType = t;
                            ScrollSpeedFloatField = fFloat;
                            break;
                        }
                    }
                    catch { }
                }
            }

            if (ScrollSettingsType == null) return;

            // 2. Find owner class (a7m : dnn) having a field of ScrollSettingsType (including inherited fields!)
            //    and the 0-param TickCameraScroll method (0x06000ce9, IL size ~68 bytes) referencing that field
            foreach (Type t in allTypes)
            {
                if (!t.IsClass || t.IsAbstract) continue;
                FieldInfo settingsField = FindFieldByTypeHierarchy(t, ScrollSettingsType);
                if (settingsField == null) continue;

                // Look for private void method with 0 params & IL body around 50..110 bytes (0x06000ce9 is 68 bytes)
                foreach (MethodInfo mi in t.GetMethods(bfInst))
                {
                    if (mi.ReturnType != typeof(void) || mi.GetParameters().Length != 0) continue;
                    MethodBody body = null;
                    try { body = mi.GetMethodBody(); } catch { }
                    if (body == null) continue;
                    byte[] il = body.GetILAsByteArray();
                    if (il != null && il.Length >= 55 && il.Length <= 90)
                    {
                        // Confirm this method references settingsField metadata token (0x7B <fieldToken>)
                        byte[] tok = BitConverter.GetBytes(settingsField.MetadataToken);
                        bool usesField = false;
                        for (int i = 0; i <= il.Length - 5; i++)
                        {
                            if (il[i] == 0x7B && il[i + 1] == tok[0] && il[i + 2] == tok[1] && il[i + 3] == tok[2] && il[i + 4] == tok[3])
                            {
                                usesField = true;
                                break;
                            }
                        }
                        if (usesField)
                        {
                            PlayfieldScrollOwnerType = t;
                            PlayfieldScrollSettingsField = settingsField;
                            TickCameraScrollMethod = mi;
                            return;
                        }
                    }
                }
            }
        }

        private void DiscoverModernCamera(Type[] allTypes)
        {
            if (PlayfieldScrollOwnerType == null) return;
            const BindingFlags bfInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

            // 1. Find Camera interface field on Playfield hierarchy (dnn.j of interface type c5m)
            Type cur = PlayfieldScrollOwnerType;
            while (cur != null && cur != typeof(object) && PlayfieldCameraField == null)
            {
                foreach (FieldInfo fi in cur.GetFields(bfInst))
                {
                    Type ft = fi.FieldType;
                    if (!ft.IsInterface) continue;
                    MethodInfo getPos = null, setPos = null, clamp3 = null;
                    foreach (MethodInfo mi in ft.GetMethods())
                    {
                        ParameterInfo[] ps = mi.GetParameters();
                        if (mi.ReturnType == typeof(Vector3) && ps.Length == 0) getPos = mi;
                        else if (mi.ReturnType == typeof(void) && ps.Length == 1 && ps[0].ParameterType == typeof(Vector3)) setPos = mi;
                        else if (mi.ReturnType == typeof(void) && ps.Length == 3 &&
                                 ps[0].ParameterType == typeof(bool) && ps[1].ParameterType == typeof(bool) && ps[2].ParameterType == typeof(bool))
                            clamp3 = mi;
                    }
                    if (getPos != null && setPos != null && clamp3 != null)
                    {
                        PlayfieldCameraField = fi;
                        CameraInterfaceType = ft;
                        CameraGetPositionMethod = getPos;
                        CameraSetPositionMethod = setPos;
                        break;
                    }
                }
                cur = cur.BaseType;
            }

            if (CameraInterfaceType == null) return;

            // 2. Discover Camera MinPos/MaxPos and exact Zoom getters/setters by probing a temporary concrete Camera instance
            var vec2Getters = new List<MethodInfo>();
            var floatGetters = new List<MethodInfo>();
            var floatSetters = new List<MethodInfo>();
            foreach (MethodInfo mi in CameraInterfaceType.GetMethods())
            {
                ParameterInfo[] ps = mi.GetParameters();
                if (mi.ReturnType == typeof(Vector2) && ps.Length == 0) vec2Getters.Add(mi);
                else if (mi.ReturnType == typeof(float) && ps.Length == 0) floatGetters.Add(mi);
                else if (mi.ReturnType == typeof(void) && ps.Length == 1 && ps[0].ParameterType == typeof(float)) floatSetters.Add(mi);
            }
            if (vec2Getters.Count >= 2)
            {
                CameraGetMinPosMethod = vec2Getters[0];
                CameraGetMaxPosMethod = vec2Getters[1];
            }

            Type camImpl = null;
            foreach (Type t in allTypes)
            {
                if (!t.IsClass || t.IsAbstract || !CameraInterfaceType.IsAssignableFrom(t)) continue;
                if (t.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null) != null)
                {
                    camImpl = t;
                    break;
                }
            }

            if (camImpl != null)
            {
                try
                {
                    object probe = Activator.CreateInstance(camImpl, true);
                    MethodInfo getMinZ = null, getMaxZ = null;
                    foreach (MethodInfo g in floatGetters)
                    {
                        float v = (float)g.Invoke(probe, null);
                        if (Math.Abs(v - 1.0f) < 0.001f) CameraGetZoomMethod = g;
                        else if (Math.Abs(v - 0.5f) < 0.001f) getMinZ = g;
                        else if (Math.Abs(v - 3.0f) < 0.001f) getMaxZ = g;
                    }

                    // Probe each void(float) setter to find exact SetZoom, SetMinZoom, SetMaxZoom
                    // (distinguishes SetZoom(1.77f) -> 1.77f from AdjustZoom(1.77f) -> 2.77f!)
                    foreach (MethodInfo s in floatSetters)
                    {
                        object p2 = Activator.CreateInstance(camImpl, true);
                        s.Invoke(p2, new object[] { 1.77f });
                        if (CameraGetZoomMethod != null && Math.Abs((float)CameraGetZoomMethod.Invoke(p2, null) - 1.77f) < 0.001f)
                            CameraSetZoomMethod = s;
                        else if (getMinZ != null && Math.Abs((float)getMinZ.Invoke(p2, null) - 1.77f) < 0.001f)
                            CameraSetMinZoomMethod = s;
                        else if (getMaxZ != null && Math.Abs((float)getMaxZ.Invoke(p2, null) - 1.77f) < 0.001f)
                            CameraSetMaxZoomMethod = s;
                    }
                }
                catch (Exception ex)
                {
                    ModLogger.Warn("Camera probe failed: " + ex.Message);
                }
            }

            // 3. On Playfield (a7m): discover WorldToScreen (Vector2(float,float,float)), SyncZoom (vs), RecalcViewport (f),
            //    and MMB drag anchor (Nullable<Point> ag) + bool (af)
            FieldInfo dnnZoomField = PlayfieldScrollOwnerType.BaseType != null
                ? FindFieldByType(PlayfieldScrollOwnerType.BaseType, typeof(float))
                : null;
            FieldInfo a7mOriginPointField = FindFieldByType(PlayfieldScrollOwnerType, typeof(Point));

            foreach (MethodInfo mi in PlayfieldScrollOwnerType.GetMethods(bfInst))
            {
                ParameterInfo[] ps = mi.GetParameters();
                if (mi.ReturnType == typeof(Vector2) && ps.Length == 3 &&
                    ps[0].ParameterType == typeof(float) && ps[1].ParameterType == typeof(float) && ps[2].ParameterType == typeof(float))
                {
                    PlayfieldWorldToScreenMethod = mi;
                }
                else if (mi.ReturnType == typeof(void) && ps.Length == 0 && mi != TickCameraScrollMethod)
                {
                    MethodBody body = null;
                    try { body = mi.GetMethodBody(); } catch { }
                    if (body == null) continue;
                    byte[] il = body.GetILAsByteArray();
                    if (il == null) continue;

                    // SyncZoom (a7m::vs): overrides virtual void() on base class (dnn) & writes dnnZoomField
                    if (mi.IsVirtual && mi.GetBaseDefinition().DeclaringType != PlayfieldScrollOwnerType &&
                        dnnZoomField != null && ContainsToken(il, 0x7D, dnnZoomField.MetadataToken))
                    {
                        PlayfieldSyncZoomMethod = mi;
                    }
                    // RecalcViewport (a7m::f): IL ~300-420 bytes, reads dnnZoomField (0x7B) & writes a7mOriginPointField (0x7D)
                    else if (il.Length >= 240 && il.Length <= 520 &&
                             dnnZoomField != null && a7mOriginPointField != null &&
                             ContainsToken(il, 0x7B, dnnZoomField.MetadataToken) &&
                             ContainsToken(il, 0x7D, a7mOriginPointField.MetadataToken))
                    {
                        PlayfieldRecalcViewportMethod = mi;
                    }
                }
            }

            // Find Nullable<Point> field (ag) and its immediately preceding bool field (af)
            FieldInfo[] pfFields = PlayfieldScrollOwnerType.GetFields(bfInst);
            for (int i = 0; i < pfFields.Length; i++)
            {
                if (pfFields[i].FieldType == typeof(Nullable<Point>))
                {
                    PlayfieldMmbDragAnchorField = pfFields[i];
                    if (i > 0 && pfFields[i - 1].FieldType == typeof(bool))
                        PlayfieldMmbDragBoolField = pfFields[i - 1];
                    break;
                }
            }
        }

        private void DiscoverUiHierarchy(Type[] allTypes)
        {
            if (PlayfieldScrollOwnerType == null) return;
            const BindingFlags bf = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

            // 1. Walk up from PlayfieldScrollOwnerType (a7m -> dnn -> euz) to locate UI base control class euz
            Type cur = PlayfieldScrollOwnerType.BaseType;
            while (cur != null && cur != typeof(object))
            {
                if (cur.BaseType == typeof(object))
                {
                    UiControlBaseType = cur;
                    break;
                }
                cur = cur.BaseType;
            }
            if (UiControlBaseType == null) return;

            // 2. Locate List<euz> children field (euz.p), HitTest euz.a(MouseState), Draw euz.iv(e6d, cp9), Update euz.ag5(e6d)
            Type listOfEuz = typeof(List<>).MakeGenericType(UiControlBaseType);
            UiControlChildrenField = FindFieldByType(UiControlBaseType, listOfEuz);

            foreach (MethodInfo mi in UiControlBaseType.GetMethods(bf))
            {
                ParameterInfo[] ps = mi.GetParameters();
                if (mi.ReturnType == UiControlBaseType && ps.Length == 1 &&
                    ps[0].ParameterType == typeof(Microsoft.Xna.Framework.Input.MouseState))
                {
                    UiControlHitTestMethod = mi;
                }
                else if (mi.IsVirtual && mi.ReturnType == typeof(void) && ps.Length == 2 &&
                         !ps[0].ParameterType.IsPrimitive && !ps[1].ParameterType.IsPrimitive)
                {
                    // Check if ps[1] holds SpriteBatch + GraphicsDevice (cp9) and ps[0] holds GameTime + MouseState (e6d)
                    FieldInfo sbF = FindFieldByType(ps[1].ParameterType, typeof(SpriteBatch));
                    FieldInfo gdF = FindFieldByType(ps[1].ParameterType, typeof(GraphicsDevice));
                    FieldInfo msF = FindFieldByType(ps[0].ParameterType, typeof(Microsoft.Xna.Framework.Input.MouseState));
                    if (sbF != null && gdF != null && msF != null)
                    {
                        UiControlDrawMethod = mi;
                        UiFrameType = ps[0].ParameterType;
                        UiFrameMouseField = msF;
                        UiDrawContextType = ps[1].ParameterType;
                        UiCtxSpriteBatchField = sbF;
                        UiCtxGraphicsDeviceField = gdF;
                        UiCtxSortModeField = FindFieldByType(UiDrawContextType, typeof(SpriteSortMode));
                        UiCtxBlendStateField = FindFieldByType(UiDrawContextType, typeof(BlendState));
                    }
                }
            }

            if (UiFrameType == null || UiDrawContextType == null) return;

            // Locate euz.ag5(e6d) virtual void(UiFrameType)
            foreach (MethodInfo mi in UiControlBaseType.GetMethods(bf))
            {
                ParameterInfo[] ps = mi.GetParameters();
                if (mi.IsVirtual && mi.ReturnType == typeof(void) && ps.Length == 1 && ps[0].ParameterType == UiFrameType)
                {
                    UiControlUpdateMethod = mi;
                    break;
                }
            }

            // Locate cp9.a(RasterizerState), cp9.a(), and cp9.g (custom batch interface field, distinct from cp9.a skin interface!)
            Type customBatchIface = null;
            foreach (MethodInfo mi in UiDrawContextType.GetMethods(bf))
            {
                ParameterInfo[] ps = mi.GetParameters();
                if (mi.ReturnType == typeof(void) && ps.Length == 1 && ps[0].ParameterType == typeof(RasterizerState))
                    UiCtxBeginMethod = mi;
                else if (mi.ReturnType == typeof(void) && ps.Length == 0)
                    UiCtxEndMethod = mi;
                else if (mi.ReturnType == typeof(void) && ps.Length == 1 && ps[0].ParameterType.IsInterface)
                    customBatchIface = ps[0].ParameterType;
                else if (mi.ReturnType.IsInterface && ps.Length == 0 && customBatchIface == null)
                    customBatchIface = mi.ReturnType;
            }
            if (customBatchIface != null)
            {
                UiCtxCustomBatchField = FindFieldByType(UiDrawContextType, customBatchIface);
            }

            // Locate euz.a4() (Visible), euz.zd() (Enabled), euz.ah() (LocalPos, short IL),
            // euz.at() (ScreenPos, longer IL), euz.g(Point) (SetPos), and euz.a3() (Size)
            UiControlVisibleMethod = UiControlBaseType.GetMethod("a4", bf, null, Type.EmptyTypes, null);
            UiControlEnabledMethod = UiControlBaseType.GetMethod("zd", bf, null, Type.EmptyTypes, null);
            UiControlScreenPosMethod = UiControlBaseType.GetMethod("at", bf, null, Type.EmptyTypes, null);
            UiControlSizeMethod = UiControlBaseType.GetMethod("a3", bf, null, Type.EmptyTypes, null);

            foreach (MethodInfo mi in UiControlBaseType.GetMethods(bf))
            {
                ParameterInfo[] ps = mi.GetParameters();
                if (mi.ReturnType == typeof(void) && ps.Length == 1 && ps[0].ParameterType == typeof(Point))
                {
                    UiControlSetPosMethod = mi;
                }
                else if (mi.ReturnType == typeof(Point) && ps.Length == 0)
                {
                    MethodBody mb = mi.GetMethodBody();
                    int ilLen = mb != null ? mb.GetILAsByteArray().Length : 999;
                    if (ilLen <= 16)
                        UiControlLocalPosMethod = mi;
                    else if (UiControlScreenPosMethod == null)
                        UiControlScreenPosMethod = mi;
                }
            }

            // 3. Locate HudRootType (ci3): subclass of UiControlBaseType that owns a Playfield field (mv : a7m)
            //    and two PortraitPanel (dl5) fields!
            foreach (Type t in allTypes)
            {
                if (!t.IsClass || t.IsAbstract || !UiControlBaseType.IsAssignableFrom(t)) continue;
                FieldInfo pfField = null;
                var sameTypeCounts = new Dictionary<Type, List<FieldInfo>>();
                foreach (FieldInfo fi in t.GetFields(bf))
                {
                    if (PlayfieldScrollOwnerType.IsAssignableFrom(fi.FieldType))
                        pfField = fi;
                    if (UiControlBaseType.IsAssignableFrom(fi.FieldType))
                    {
                        List<FieldInfo> lst;
                        if (!sameTypeCounts.TryGetValue(fi.FieldType, out lst))
                        {
                            lst = new List<FieldInfo>();
                            sameTypeCounts[fi.FieldType] = lst;
                        }
                        lst.Add(fi);
                    }
                }
                if (pfField == null) continue;

                // ci3 has 2 fields of dl5 (g, h) and 5 fields of doz (u..y) plus >= 8 distinct euz widget fields
                if (sameTypeCounts.Count >= 8)
                {
                    HudRootType = t;
                    HudPlayfieldField = pfField;

                    foreach (var kv in sameTypeCounts)
                    {
                        if (kv.Value.Count == 2 && FindFieldByType(kv.Key, typeof(float)) != null)
                        {
                            PortraitPanelType = kv.Key;
                            HudPlayerPortraitField = kv.Value[0];
                            HudTargetPortraitField = kv.Value[1];
                        }
                        else if (kv.Value.Count >= 4)
                        {
                            HudSmallButtonFields.AddRange(kv.Value);
                        }
                    }

                    // Bind standard ci3 HUD fields cleanly (verified by structural type signatures)
                    HudSystemMenuField = t.GetField("i", bf);
                    HudZoneSecurityField = t.GetField("p", bf);
                    HudActionBarField = t.GetField("j", bf);
                    HudXpBarField = t.GetField("k", bf);
                    HudBeltBarField = t.GetField("l", bf);
                    HudCombatLogField = t.GetField("m", bf);
                    HudCombatControlsField = t.GetField("o", bf);
                    break;
                }
            }

            // 4. Discover WindowBaseType (a9t) and draggable side/corner window types
            DiscoverInventoryWindows(allTypes);

            // 5. Discover NPC Dialog window (d49) and Tooltip renderer (b5j.a + b5j.g)
            DiscoverDialogAndTooltip(allTypes);
        }

        private void DiscoverDialogAndTooltip(Type[] allTypes)
        {
            if (UiControlBaseType == null || UiDrawContextType == null || UiFrameType == null) return;
            const BindingFlags bf = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            Module mod = UiControlBaseType.Module;

            foreach (Type t in allTypes)
            {
                if (!t.IsClass || t.IsAbstract) continue;

                // 1. Dialog window (d49): subclass of euz (not a9t) containing "dialogController" and "::Continue.::" / "::End Dialog.::"
                if (DialogWindowType == null && UiControlBaseType.IsAssignableFrom(t) &&
                    t != UiControlBaseType && (WindowBaseType == null || !WindowBaseType.IsAssignableFrom(t)))
                {
                    bool hasCtrl = false, hasContinue = false;
                    var members = new List<MethodBase>();
                    members.AddRange(t.GetConstructors(bf));
                    members.AddRange(t.GetMethods(bf));
                    foreach (MethodBase mb in members)
                    {
                        MethodBody body = mb.GetMethodBody();
                        if (body == null) continue;
                        byte[] il = body.GetILAsByteArray();
                        for (int i = 0; i <= il.Length - 5; i++)
                        {
                            if (il[i] != 0x72) continue;
                            int tok = BitConverter.ToInt32(il, i + 1);
                            if ((tok & 0xFF000000) != 0x70000000) continue;
                            string s;
                            try { s = mod.ResolveString(tok); }
                            catch { continue; }
                            if (s == "dialogController") hasCtrl = true;
                            else if (s == "::Continue.::" || s == "::End Dialog.::") hasContinue = true;
                        }
                        if (hasCtrl && hasContinue) break;
                    }
                    if (hasCtrl && hasContinue)
                        DialogWindowType = t;
                }

                // 2. Tooltip box renderer (b5j): base Object, has Rectangle field (g) + void method(*, cp9, e6d)
                if (TooltipDrawMethod == null && t.BaseType == typeof(object))
                {
                    FieldInfo rectF = FindFieldByType(t, typeof(Rectangle));
                    if (rectF != null)
                    {
                        foreach (MethodInfo mi in t.GetMethods(bf))
                        {
                            ParameterInfo[] ps = mi.GetParameters();
                            if (mi.ReturnType == typeof(void) && ps.Length == 3 &&
                                ps[1].ParameterType == UiDrawContextType &&
                                ps[2].ParameterType == UiFrameType)
                            {
                                TooltipBoxType = t;
                                TooltipDrawMethod = mi;
                                TooltipRectField = rectF;
                                break;
                            }
                        }
                    }
                }
            }
        }

        private void DiscoverInventoryWindows(Type[] allTypes)
        {
            if (UiControlBaseType == null) return;
            const BindingFlags bf = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            Type buttonType = HudSmallButtonFields.Count > 0 ? HudSmallButtonFields[0].FieldType : null;

            // Locate a9t: subclass of euz with int title-height, bool show-close, string, close-button field, and >= 8 direct subclasses
            var subclassCounts = new Dictionary<Type, int>();
            foreach (Type t in allTypes)
            {
                if (t.IsClass && t.BaseType != null && UiControlBaseType.IsAssignableFrom(t.BaseType) && t.BaseType != UiControlBaseType)
                {
                    int c;
                    subclassCounts.TryGetValue(t.BaseType, out c);
                    subclassCounts[t.BaseType] = c + 1;
                }
            }

            foreach (var kv in subclassCounts)
            {
                if (kv.Value < 8) continue;
                Type cand = kv.Key;
                FieldInfo fInt = FindFieldByType(cand, typeof(int));
                FieldInfo fBool = FindFieldByType(cand, typeof(bool));
                FieldInfo fStr = FindFieldByType(cand, typeof(string));
                FieldInfo fClose = buttonType != null ? FindFieldByType(cand, buttonType) : null;
                if (fInt != null && fBool != null && fStr != null && (buttonType == null || fClose != null))
                {
                    WindowBaseType = cand;
                    WindowTitleHeightField = fInt;
                    WindowCloseButtonField = fClose;
                    break;
                }
            }

            if (WindowBaseType == null) return;

            // Identify the draggable side/corner panel subclasses of a9t via their unique UI string signatures:
            //   evh: Player Inventory & Equipment ("CharInventory_Button_Sort" / "SystemBar_Inventory")
            //   c15: Container / Loot / Companion Pack ("Take all" + "container")
            //   zj : Vehicle Cargo Inventory ("vehicle" + "container")
            //   b6o: Trade / Merchant Inventory ("Trading with ")
            //   eed: Crafting ("SelectedBlueprint" / "Crafting")
            //   dhn: Notes ("Notes") & c6a: Custom Notes ("Custom Notes")
            //   ax3: Psi ("PsiWindow_Caption" / "Concepts/Innervate")
            //   ckj: Oddities ("Oddities")
            //   dm1: Combat Stats ("CombatStatTooltips/Health" / "BaseAbilities/HeavyWeapons_Full")
            Module mod = WindowBaseType.Module;
            foreach (Type t in allTypes)
            {
                if (!t.IsClass || t.IsAbstract || !WindowBaseType.IsAssignableFrom(t) || t == WindowBaseType)
                    continue;

                bool matched = false;
                bool hasTakeAll = false, hasContainer = false, hasVehicle = false;
                List<MethodBase> members = new List<MethodBase>();
                members.AddRange(t.GetConstructors(bf));
                members.AddRange(t.GetMethods(bf));

                foreach (MethodBase mb in members)
                {
                    MethodBody body = mb.GetMethodBody();
                    if (body == null) continue;
                    byte[] il = body.GetILAsByteArray();
                    for (int i = 0; i <= il.Length - 5; i++)
                    {
                        if (il[i] != 0x72) continue; // ldstr
                        int tok = BitConverter.ToInt32(il, i + 1);
                        if ((tok & 0xFF000000) != 0x70000000) continue;
                        string s;
                        try { s = mod.ResolveString(tok); }
                        catch { continue; }
                        if (s == null) continue;

                        if (s == "CharInventory_Button_Sort" || s == "SystemBar_Inventory" ||
                            s == "Trading with " ||
                            s == "SelectedBlueprint" || s == "Crafting" ||
                            s == "Notes" || s == "Custom Notes" ||
                            s == "PsiWindow_Caption" || s == "Concepts/Innervate" ||
                            s == "Oddities" ||
                            s == "CombatStatTooltips/Health" || s == "BaseAbilities/HeavyWeapons_Full")
                        {
                            matched = true;
                            break;
                        }
                        else if (s == "Take all") hasTakeAll = true;
                        else if (s == "container") hasContainer = true;
                        else if (s == "vehicle") hasVehicle = true;
                    }
                    if (matched) break;
                }

                if (matched || (hasTakeAll && hasContainer) || (hasVehicle && hasContainer))
                {
                    InventoryWindowTypes.Add(t);
                }
            }
        }

        private static bool ContainsToken(byte[] il, byte opcode, int metadataToken)
        {
            byte[] tok = BitConverter.GetBytes(metadataToken);
            for (int i = 0; i <= il.Length - 5; i++)
            {
                if (il[i] == opcode && il[i + 1] == tok[0] && il[i + 2] == tok[1] && il[i + 3] == tok[2] && il[i + 4] == tok[3])
                    return true;
            }
            return false;
        }

        public GraphicsDeviceManager GetGraphicsDeviceManager(Game game)
        {
            if (game == null || GraphicsDeviceManagerField == null) return null;
            return GraphicsDeviceManagerField.GetValue(game) as GraphicsDeviceManager;
        }

        public static FieldInfo FindFieldByType(Type owner, Type fieldType)
        {
            const BindingFlags bf = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            foreach (FieldInfo fi in owner.GetFields(bf))
            {
                if (fi.FieldType == fieldType)
                    return fi;
            }
            return null;
        }

        public static FieldInfo FindFieldByTypeHierarchy(Type owner, Type fieldType)
        {
            Type cur = owner;
            while (cur != null && cur != typeof(object))
            {
                FieldInfo fi = FindFieldByType(cur, fieldType);
                if (fi != null) return fi;
                cur = cur.BaseType;
            }
            return null;
        }
    }
}

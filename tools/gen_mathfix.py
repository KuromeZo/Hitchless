# Generates MathFix.cs: managed-side replacements for Unity math that otherwise boxes on the game heap.
V3,V2,Q,F,I,B='Vector3','Vector2','Quaternion','float','int','bool'
E=[]  # (type, name, kind, args, ret, body)   kind: m=method, g=instance getter, s=static getter
def m(t,n,args,ret,body): E.append((t,n,'m',args,ret,body))
def g(t,n,ret,body): E.append((t,n,'g',[],ret,body))
def s(t,n,ret,body): E.append((t,n,'s',[],ret,body))
a0,a1,a2='__0','__1','__2'
# Vector3 (Unity 2019.4 C# reference implementations, written field by field)
m(V3,'op_Addition',[V3,V3],V3,'r = V(__0.x + __1.x, __0.y + __1.y, __0.z + __1.z);')
m(V3,'op_Subtraction',[V3,V3],V3,'r = V(__0.x - __1.x, __0.y - __1.y, __0.z - __1.z);')
m(V3,'op_UnaryNegation',[V3],V3,'r = V(-__0.x, -__0.y, -__0.z);')
m(V3,'op_Multiply',[V3,F],V3,'r = V(__0.x * __1, __0.y * __1, __0.z * __1);')
m(V3,'op_Multiply',[F,V3],V3,'r = V(__1.x * __0, __1.y * __0, __1.z * __0);')
m(V3,'op_Division',[V3,F],V3,'r = V(__0.x / __1, __0.y / __1, __0.z / __1);')
m(V3,'op_Equality',[V3,V3],B,'r = Eq3(__0, __1);')
m(V3,'op_Inequality',[V3,V3],B,'r = !Eq3(__0, __1);')
m(V3,'Dot',[V3,V3],F,'r = __0.x * __1.x + __0.y * __1.y + __0.z * __1.z;')
m(V3,'Cross',[V3,V3],V3,'r = V(__0.y * __1.z - __0.z * __1.y, __0.z * __1.x - __0.x * __1.z, __0.x * __1.y - __0.y * __1.x);')
m(V3,'Distance',[V3,V3],F,'float dx = __0.x - __1.x, dy = __0.y - __1.y, dz = __0.z - __1.z; r = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);')
m(V3,'Magnitude',[V3],F,'r = Mag3(__0);')
m(V3,'Normalize',[V3],V3,'r = Norm3(__0);')
m(V3,'Lerp',[V3,V3,F],V3,'float t = Clamp01(__2); r = V(__0.x + (__1.x - __0.x) * t, __0.y + (__1.y - __0.y) * t, __0.z + (__1.z - __0.z) * t);')
m(V3,'LerpUnclamped',[V3,V3,F],V3,'float t = __2; r = V(__0.x + (__1.x - __0.x) * t, __0.y + (__1.y - __0.y) * t, __0.z + (__1.z - __0.z) * t);')
m(V3,'Scale',[V3,V3],V3,'r = V(__0.x * __1.x, __0.y * __1.y, __0.z * __1.z);')
m(V3,'Min',[V3,V3],V3,'r = V(Min(__0.x, __1.x), Min(__0.y, __1.y), Min(__0.z, __1.z));')
m(V3,'Max',[V3,V3],V3,'r = V(Max(__0.x, __1.x), Max(__0.y, __1.y), Max(__0.z, __1.z));')
g(V3,'magnitude',F,'r = Mag3(__instance);')
g(V3,'sqrMagnitude',F,'r = __instance.x * __instance.x + __instance.y * __instance.y + __instance.z * __instance.z;')
g(V3,'normalized',V3,'r = Norm3(__instance);')
for n,(x,y,z) in {'zero':(0,0,0),'one':(1,1,1),'forward':(0,0,1),'back':(0,0,-1),'up':(0,1,0),'down':(0,-1,0),'left':(-1,0,0),'right':(1,0,0)}.items():
    s(V3,n,V3,f'r = V({x}f, {y}f, {z}f);')
m(V2,'op_Implicit',[V3],V2,'r = V2(__0.x, __0.y);')
# Vector2
m(V2,'op_Addition',[V2,V2],V2,'r = V2(__0.x + __1.x, __0.y + __1.y);')
m(V2,'op_Subtraction',[V2,V2],V2,'r = V2(__0.x - __1.x, __0.y - __1.y);')
m(V2,'op_Multiply',[V2,F],V2,'r = V2(__0.x * __1, __0.y * __1);')
m(V2,'op_Division',[V2,F],V2,'r = V2(__0.x / __1, __0.y / __1);')
m(V2,'Dot',[V2,V2],F,'r = __0.x * __1.x + __0.y * __1.y;')
m(V2,'Distance',[V2,V2],F,'float dx = __0.x - __1.x, dy = __0.y - __1.y; r = (float)Math.Sqrt(dx * dx + dy * dy);')
g(V2,'magnitude',F,'r = (float)Math.Sqrt(__instance.x * __instance.x + __instance.y * __instance.y);')
g(V2,'sqrMagnitude',F,'r = __instance.x * __instance.x + __instance.y * __instance.y;')
m(V2,'op_Implicit',[V2],V3,'r = V(__0.x, __0.y, 0f);')
s(V2,'zero',V2,'r = V2(0f, 0f);')
# Quaternion
m(Q,'op_Multiply',[Q,Q],Q,'r = QMul(__0, __1);')
m(Q,'op_Multiply',[Q,V3],V3,'r = QRot(__0, __1);')
m(Q,'Dot',[Q,Q],F,'r = __0.x * __1.x + __0.y * __1.y + __0.z * __1.z + __0.w * __1.w;')
s(Q,'identity',Q,'r = default; r.x = 0f; r.y = 0f; r.z = 0f; r.w = 1f;')
# Mathf
m('Mathf','Clamp',[F,F,F],F,'float v = __0; if (v < __1) v = __1; else if (v > __2) v = __2; r = v;')
m('Mathf','Clamp',[I,I,I],I,'int v = __0; if (v < __1) v = __1; else if (v > __2) v = __2; r = v;')
m('Mathf','Clamp01',[F],F,'r = Clamp01(__0);')
m('Mathf','Min',[F,F],F,'r = Min(__0, __1);')
m('Mathf','Max',[F,F],F,'r = Max(__0, __1);')
m('Mathf','Min',[I,I],I,'r = __0 < __1 ? __0 : __1;')
m('Mathf','Max',[I,I],I,'r = __0 > __1 ? __0 : __1;')
m('Mathf','Abs',[F],F,'r = Math.Abs(__0);')
m('Mathf','Lerp',[F,F,F],F,'r = __0 + (__1 - __0) * Clamp01(__2);')
m('Mathf','LerpUnclamped',[F,F,F],F,'r = __0 + (__1 - __0) * __2;')
m('Mathf','InverseLerp',[F,F,F],F,'r = __0 != __1 ? Clamp01((__2 - __0) / (__1 - __0)) : 0f;')
m('Mathf','Sqrt',[F],F,'r = (float)Math.Sqrt(__0);')
m('Mathf','Sign',[F],F,'r = __0 >= 0f ? 1f : -1f;')
m('Mathf','Floor',[F],F,'r = (float)Math.Floor(__0);')
m('Mathf','Ceil',[F],F,'r = (float)Math.Ceiling(__0);')
m('Mathf','Round',[F],F,'r = (float)Math.Round(__0);')
m('Mathf','FloorToInt',[F],I,'r = (int)Math.Floor(__0);')
m('Mathf','CeilToInt',[F],I,'r = (int)Math.Ceiling(__0);')
m('Mathf','RoundToInt',[F],I,'r = (int)Math.Round(__0);')
m('Mathf','Sin',[F],F,'r = (float)Math.Sin(__0);')
m('Mathf','Cos',[F],F,'r = (float)Math.Cos(__0);')
m('Mathf','Atan2',[F,F],F,'r = (float)Math.Atan2(__0, __1);')
m('Mathf','MoveTowards',[F,F,F],F,'r = Math.Abs(__1 - __0) <= __2 ? __1 : __0 + (__1 - __0 >= 0f ? 1f : -1f) * __2;')

out=[]
out.append('''// <auto-generated> by gen.py: managed replacements for Unity math called by mods. </auto-generated>
using System;
using HarmonyLib;
using UnityEngine;

namespace PerfTweaks
{
    internal static partial class MathFix
    {
        static readonly (Type type, string name, char kind, Type[] args, string pre, string post)[] Targets =
        {''')
for i,(t,n,k,args,ret,body) in enumerate(E):
    at='null' if k!='m' else 'new[] { '+', '.join(f'typeof({x})' for x in args)+' }'
    out.append(f'            (typeof({t}), "{n}", \'{k}\', {at}, "P{i}", "Q{i}"),')
out.append('        };')
out.append(f'        internal const int Count = {len(E)};')
for i,(t,n,k,args,ret,body) in enumerate(E):
    if k=='m': ps=', '.join(f'{x} __{j}' for j,x in enumerate(args))+', '
    elif k=='g': ps=f'ref {t} __instance, '
    else: ps=''
    out.append(f'        static bool P{i}({ps}ref {ret} __result, out {ret} __state) {{ {ret} r; {body} __state = r; if (On[{i}]) {{ __result = r; return false; }} return true; }}')
    out.append(f'        static void Q{i}({ret} __result, {ret} __state) {{ if (!On[{i}] && !Bad[{i}]) Check({i}, Same(__result, __state)); }}')
out.append('    }\n}')
open('/mnt/project-files/PerfTweaks/src/MathFix.Generated.cs','w').write('\n'.join(out))
print(len(E))

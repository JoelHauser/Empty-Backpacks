using System;
using UnityEngine;

namespace DynamicBackpacks
{
    /// <summary>
    /// Managed copies of the Unity math this mod uses. On IL2CPP every Mathf function, every Vector2/3/4 and
    /// Color operator, and even Vector2.zero or Rect.width is an il2cpp_runtime_invoke whose result comes back
    /// boxed on the IL2CPP heap: a native round trip and a garbage allocation where Mono ran a few instructions.
    /// These read and write the structs' public fields directly and follow Unity's own C# (same formulas,
    /// epsilons and rounding), so results match. tools/managedmath rewrites call sites to use them.
    /// </summary>
    internal static class UMath
    {
        private const float Epsilon2 = 0.00001f;   // Vector2/3/4 kEpsilon

        // ---- Mathf -----------------------------------------------------------------------------

        public static float Sin(float f) => (float)Math.Sin(f);
        public static float Cos(float f) => (float)Math.Cos(f);
        public static float Tan(float f) => (float)Math.Tan(f);
        public static float Asin(float f) => (float)Math.Asin(f);
        public static float Acos(float f) => (float)Math.Acos(f);
        public static float Atan(float f) => (float)Math.Atan(f);
        public static float Atan2(float y, float x) => (float)Math.Atan2(y, x);
        public static float Sqrt(float f) => (float)Math.Sqrt(f);
        public static float Abs(float f) => Math.Abs(f);
        public static int Abs(int value) => Math.Abs(value);
        public static float Min(float a, float b) => a < b ? a : b;
        public static int Min(int a, int b) => a < b ? a : b;
        public static float Max(float a, float b) => a > b ? a : b;
        public static int Max(int a, int b) => a > b ? a : b;

        public static float Min(params float[] values)
        {
            if (values.Length == 0) return 0;
            float m = values[0];
            for (int i = 1; i < values.Length; i++) if (values[i] < m) m = values[i];
            return m;
        }

        public static int Min(params int[] values)
        {
            if (values.Length == 0) return 0;
            int m = values[0];
            for (int i = 1; i < values.Length; i++) if (values[i] < m) m = values[i];
            return m;
        }

        public static float Max(params float[] values)
        {
            if (values.Length == 0) return 0;
            float m = values[0];
            for (int i = 1; i < values.Length; i++) if (values[i] > m) m = values[i];
            return m;
        }

        public static int Max(params int[] values)
        {
            if (values.Length == 0) return 0;
            int m = values[0];
            for (int i = 1; i < values.Length; i++) if (values[i] > m) m = values[i];
            return m;
        }

        public static float Pow(float f, float p) => (float)Math.Pow(f, p);
        public static float Exp(float power) => (float)Math.Exp(power);
        public static float Log(float f, float p) => (float)Math.Log(f, p);
        public static float Log(float f) => (float)Math.Log(f);
        public static float Log10(float f) => (float)Math.Log10(f);
        public static float Ceil(float f) => (float)Math.Ceiling(f);
        public static float Floor(float f) => (float)Math.Floor(f);
        public static float Round(float f) => (float)Math.Round(f);
        public static int CeilToInt(float f) => (int)Math.Ceiling(f);
        public static int FloorToInt(float f) => (int)Math.Floor(f);
        public static int RoundToInt(float f) => (int)Math.Round(f);
        public static float Sign(float f) => f >= 0f ? 1f : -1f;

        public static float Clamp(float value, float min, float max)
        {
            if (value < min) value = min;
            else if (value > max) value = max;
            return value;
        }

        public static int Clamp(int value, int min, int max)
        {
            if (value < min) value = min;
            else if (value > max) value = max;
            return value;
        }

        public static float Clamp01(float value)
        {
            if (value < 0f) return 0f;
            if (value > 1f) return 1f;
            return value;
        }

        public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
        public static float LerpUnclamped(float a, float b, float t) => a + (b - a) * t;

        public static float LerpAngle(float a, float b, float t)
        {
            float delta = Repeat(b - a, 360f);
            if (delta > 180f) delta -= 360f;
            return a + delta * Clamp01(t);
        }

        public static float MoveTowards(float current, float target, float maxDelta)
        {
            if (Math.Abs(target - current) <= maxDelta) return target;
            return current + Sign(target - current) * maxDelta;
        }

        public static float SmoothStep(float from, float to, float t)
        {
            t = Clamp01(t);
            t = -2f * t * t * t + 3f * t * t;
            return to * t + from * (1f - t);
        }

        public static bool Approximately(float a, float b) =>
            Math.Abs(b - a) < Max(0.000001f * Max(Math.Abs(a), Math.Abs(b)), float.Epsilon * 8);

        public static float Repeat(float t, float length) => Clamp(t - Floor(t / length) * length, 0f, length);

        public static float PingPong(float t, float length)
        {
            t = Repeat(t, length * 2f);
            return length - Math.Abs(t - length);
        }

        public static float InverseLerp(float a, float b, float value) => a != b ? Clamp01((value - a) / (b - a)) : 0f;

        public static float DeltaAngle(float current, float target)
        {
            float delta = Repeat(target - current, 360f);
            if (delta > 180f) delta -= 360f;
            return delta;
        }

        // ---- Vector2 ---------------------------------------------------------------------------

        public static Vector2 V2(float x, float y) => new Vector2 { x = x, y = y };
        public static readonly Vector2 Vector2Zero = V2(0f, 0f);
        public static readonly Vector2 Vector2One = V2(1f, 1f);
        public static readonly Vector2 Vector2Up = V2(0f, 1f);
        public static readonly Vector2 Vector2Down = V2(0f, -1f);
        public static readonly Vector2 Vector2Left = V2(-1f, 0f);
        public static readonly Vector2 Vector2Right = V2(1f, 0f);

        public static Vector2 Add(Vector2 a, Vector2 b) => V2(a.x + b.x, a.y + b.y);
        public static Vector2 Sub(Vector2 a, Vector2 b) => V2(a.x - b.x, a.y - b.y);
        public static Vector2 Mul(Vector2 a, Vector2 b) => V2(a.x * b.x, a.y * b.y);
        public static Vector2 Div(Vector2 a, Vector2 b) => V2(a.x / b.x, a.y / b.y);
        public static Vector2 Neg(Vector2 a) => V2(-a.x, -a.y);
        public static Vector2 Mul(Vector2 a, float d) => V2(a.x * d, a.y * d);
        public static Vector2 Mul(float d, Vector2 a) => V2(a.x * d, a.y * d);
        public static Vector2 Div(Vector2 a, float d) => V2(a.x / d, a.y / d);

        public static bool Eq(Vector2 lhs, Vector2 rhs)
        {
            float dx = lhs.x - rhs.x, dy = lhs.y - rhs.y;
            return dx * dx + dy * dy < Epsilon2 * Epsilon2;
        }

        public static bool Neq(Vector2 lhs, Vector2 rhs) => !Eq(lhs, rhs);
        public static float Magnitude(Vector2 v) => (float)Math.Sqrt(v.x * v.x + v.y * v.y);
        public static float SqrMagnitude(Vector2 v) => v.x * v.x + v.y * v.y;

        public static Vector2 Normalized(Vector2 v)
        {
            float mag = Magnitude(v);
            return mag > Epsilon2 ? Div(v, mag) : Vector2Zero;
        }

        public static Vector2 Lerp(Vector2 a, Vector2 b, float t)
        {
            t = Clamp01(t);
            return V2(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t);
        }

        public static Vector2 LerpUnclamped(Vector2 a, Vector2 b, float t) => V2(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t);
        public static float Dot(Vector2 lhs, Vector2 rhs) => lhs.x * rhs.x + lhs.y * rhs.y;

        public static float Distance(Vector2 a, Vector2 b)
        {
            float dx = a.x - b.x, dy = a.y - b.y;
            return (float)Math.Sqrt(dx * dx + dy * dy);
        }

        public static Vector2 Scale(Vector2 a, Vector2 b) => V2(a.x * b.x, a.y * b.y);
        public static Vector2 Min(Vector2 a, Vector2 b) => V2(Min(a.x, b.x), Min(a.y, b.y));
        public static Vector2 Max(Vector2 a, Vector2 b) => V2(Max(a.x, b.x), Max(a.y, b.y));

        public static Vector2 ClampMagnitude(Vector2 vector, float maxLength)
        {
            float sqr = SqrMagnitude(vector);
            if (sqr > maxLength * maxLength)
            {
                float mag = (float)Math.Sqrt(sqr);
                return V2(vector.x / mag * maxLength, vector.y / mag * maxLength);
            }
            return vector;
        }

        public static Vector2 MoveTowards(Vector2 current, Vector2 target, float maxDistanceDelta)
        {
            float tx = target.x - current.x, ty = target.y - current.y;
            float sq = tx * tx + ty * ty;
            if (sq == 0 || (maxDistanceDelta >= 0 && sq <= maxDistanceDelta * maxDistanceDelta)) return target;
            float dist = (float)Math.Sqrt(sq);
            return V2(current.x + tx / dist * maxDistanceDelta, current.y + ty / dist * maxDistanceDelta);
        }

        // ---- Vector3 ---------------------------------------------------------------------------

        public static Vector3 V3(float x, float y, float z) => new Vector3 { x = x, y = y, z = z };
        public static readonly Vector3 Vector3Zero = V3(0f, 0f, 0f);
        public static readonly Vector3 Vector3One = V3(1f, 1f, 1f);
        public static readonly Vector3 Vector3Up = V3(0f, 1f, 0f);
        public static readonly Vector3 Vector3Down = V3(0f, -1f, 0f);
        public static readonly Vector3 Vector3Left = V3(-1f, 0f, 0f);
        public static readonly Vector3 Vector3Right = V3(1f, 0f, 0f);
        public static readonly Vector3 Vector3Forward = V3(0f, 0f, 1f);
        public static readonly Vector3 Vector3Back = V3(0f, 0f, -1f);

        public static Vector3 Add(Vector3 a, Vector3 b) => V3(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3 Sub(Vector3 a, Vector3 b) => V3(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vector3 Neg(Vector3 a) => V3(-a.x, -a.y, -a.z);
        public static Vector3 Mul(Vector3 a, float d) => V3(a.x * d, a.y * d, a.z * d);
        public static Vector3 Mul(float d, Vector3 a) => V3(a.x * d, a.y * d, a.z * d);
        public static Vector3 Div(Vector3 a, float d) => V3(a.x / d, a.y / d, a.z / d);

        public static bool Eq(Vector3 lhs, Vector3 rhs)
        {
            float dx = lhs.x - rhs.x, dy = lhs.y - rhs.y, dz = lhs.z - rhs.z;
            return dx * dx + dy * dy + dz * dz < Epsilon2 * Epsilon2;
        }

        public static bool Neq(Vector3 lhs, Vector3 rhs) => !Eq(lhs, rhs);
        public static float Magnitude(Vector3 v) => (float)Math.Sqrt(v.x * v.x + v.y * v.y + v.z * v.z);
        public static float SqrMagnitude(Vector3 v) => v.x * v.x + v.y * v.y + v.z * v.z;

        public static Vector3 Normalized(Vector3 v)
        {
            float mag = Magnitude(v);
            return mag > Epsilon2 ? Div(v, mag) : Vector3Zero;
        }

        public static Vector3 Lerp(Vector3 a, Vector3 b, float t)
        {
            t = Clamp01(t);
            return V3(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t);
        }

        public static Vector3 LerpUnclamped(Vector3 a, Vector3 b, float t) =>
            V3(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t);

        public static float Dot(Vector3 lhs, Vector3 rhs) => lhs.x * rhs.x + lhs.y * rhs.y + lhs.z * rhs.z;

        public static Vector3 Cross(Vector3 lhs, Vector3 rhs) =>
            V3(lhs.y * rhs.z - lhs.z * rhs.y, lhs.z * rhs.x - lhs.x * rhs.z, lhs.x * rhs.y - lhs.y * rhs.x);

        public static float Distance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x, dy = a.y - b.y, dz = a.z - b.z;
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        public static Vector3 Scale(Vector3 a, Vector3 b) => V3(a.x * b.x, a.y * b.y, a.z * b.z);
        public static Vector3 Min(Vector3 a, Vector3 b) => V3(Min(a.x, b.x), Min(a.y, b.y), Min(a.z, b.z));
        public static Vector3 Max(Vector3 a, Vector3 b) => V3(Max(a.x, b.x), Max(a.y, b.y), Max(a.z, b.z));

        public static Vector3 ClampMagnitude(Vector3 vector, float maxLength)
        {
            float sqr = SqrMagnitude(vector);
            if (sqr > maxLength * maxLength)
            {
                float mag = (float)Math.Sqrt(sqr);
                return V3(vector.x / mag * maxLength, vector.y / mag * maxLength, vector.z / mag * maxLength);
            }
            return vector;
        }

        public static Vector3 MoveTowards(Vector3 current, Vector3 target, float maxDistanceDelta)
        {
            float tx = target.x - current.x, ty = target.y - current.y, tz = target.z - current.z;
            float sq = tx * tx + ty * ty + tz * tz;
            if (sq == 0 || (maxDistanceDelta >= 0 && sq <= maxDistanceDelta * maxDistanceDelta)) return target;
            float dist = (float)Math.Sqrt(sq);
            return V3(current.x + tx / dist * maxDistanceDelta, current.y + ty / dist * maxDistanceDelta, current.z + tz / dist * maxDistanceDelta);
        }

        // ---- Vector4 ---------------------------------------------------------------------------

        public static Vector4 V4(float x, float y, float z, float w) => new Vector4 { x = x, y = y, z = z, w = w };
        public static readonly Vector4 Vector4Zero = V4(0f, 0f, 0f, 0f);
        public static readonly Vector4 Vector4One = V4(1f, 1f, 1f, 1f);
        public static Vector4 Add(Vector4 a, Vector4 b) => V4(a.x + b.x, a.y + b.y, a.z + b.z, a.w + b.w);
        public static Vector4 Sub(Vector4 a, Vector4 b) => V4(a.x - b.x, a.y - b.y, a.z - b.z, a.w - b.w);
        public static Vector4 Neg(Vector4 a) => V4(-a.x, -a.y, -a.z, -a.w);
        public static Vector4 Mul(Vector4 a, float d) => V4(a.x * d, a.y * d, a.z * d, a.w * d);
        public static Vector4 Mul(float d, Vector4 a) => V4(a.x * d, a.y * d, a.z * d, a.w * d);
        public static Vector4 Div(Vector4 a, float d) => V4(a.x / d, a.y / d, a.z / d, a.w / d);

        public static bool Eq(Vector4 lhs, Vector4 rhs)
        {
            float dx = lhs.x - rhs.x, dy = lhs.y - rhs.y, dz = lhs.z - rhs.z, dw = lhs.w - rhs.w;
            return dx * dx + dy * dy + dz * dz + dw * dw < Epsilon2 * Epsilon2;
        }

        public static bool Neq(Vector4 lhs, Vector4 rhs) => !Eq(lhs, rhs);

        public static Vector4 Lerp(Vector4 a, Vector4 b, float t)
        {
            t = Clamp01(t);
            return V4(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t, a.w + (b.w - a.w) * t);
        }

        // ---- conversions -----------------------------------------------------------------------

        public static Vector2 ToVector2(Vector3 v) => V2(v.x, v.y);
        public static Vector2 ToVector2(Vector4 v) => V2(v.x, v.y);
        public static Vector3 ToVector3(Vector2 v) => V3(v.x, v.y, 0f);
        public static Vector3 ToVector3(Vector4 v) => V3(v.x, v.y, v.z);
        public static Vector4 ToVector4(Vector2 v) => V4(v.x, v.y, 0f, 0f);
        public static Vector4 ToVector4(Vector3 v) => V4(v.x, v.y, v.z, 0f);
        public static Vector4 ToVector4(Color c) => V4(c.r, c.g, c.b, c.a);
        public static Color ToColor(Vector4 v) => C(v.x, v.y, v.z, v.w);
        public static Color ToColor(Color32 c) => C(c.r / 255f, c.g / 255f, c.b / 255f, c.a / 255f);

        public static Color32 ToColor32(Color c) => new Color32
        {
            r = (byte)Round(Clamp01(c.r) * 255f),
            g = (byte)Round(Clamp01(c.g) * 255f),
            b = (byte)Round(Clamp01(c.b) * 255f),
            a = (byte)Round(Clamp01(c.a) * 255f),
        };

        // ---- Color -----------------------------------------------------------------------------

        public static Color C(float r, float g, float b, float a) => new Color { r = r, g = g, b = b, a = a };
        public static readonly Color ColorWhite = C(1f, 1f, 1f, 1f);
        public static readonly Color ColorBlack = C(0f, 0f, 0f, 1f);
        public static readonly Color ColorClear = C(0f, 0f, 0f, 0f);
        public static readonly Color ColorRed = C(1f, 0f, 0f, 1f);
        public static readonly Color ColorGreen = C(0f, 1f, 0f, 1f);
        public static readonly Color ColorBlue = C(0f, 0f, 1f, 1f);
        public static readonly Color ColorYellow = C(1f, 235f / 255f, 4f / 255f, 1f);
        public static readonly Color ColorCyan = C(0f, 1f, 1f, 1f);
        public static readonly Color ColorMagenta = C(1f, 0f, 1f, 1f);
        public static readonly Color ColorGray = C(0.5f, 0.5f, 0.5f, 1f);
        public static readonly Color ColorGrey = ColorGray;

        public static Color Add(Color a, Color b) => C(a.r + b.r, a.g + b.g, a.b + b.b, a.a + b.a);
        public static Color Sub(Color a, Color b) => C(a.r - b.r, a.g - b.g, a.b - b.b, a.a - b.a);
        public static Color Mul(Color a, Color b) => C(a.r * b.r, a.g * b.g, a.b * b.b, a.a * b.a);
        public static Color Mul(Color a, float b) => C(a.r * b, a.g * b, a.b * b, a.a * b);
        public static Color Mul(float b, Color a) => C(a.r * b, a.g * b, a.b * b, a.a * b);
        public static Color Div(Color a, float b) => C(a.r / b, a.g / b, a.b / b, a.a / b);
        public static bool Eq(Color lhs, Color rhs) => Eq(ToVector4(lhs), ToVector4(rhs));
        public static bool Neq(Color lhs, Color rhs) => !Eq(lhs, rhs);

        public static Color Lerp(Color a, Color b, float t)
        {
            t = Clamp01(t);
            return C(a.r + (b.r - a.r) * t, a.g + (b.g - a.g) * t, a.b + (b.b - a.b) * t, a.a + (b.a - a.a) * t);
        }

        public static Color LerpUnclamped(Color a, Color b, float t) =>
            C(a.r + (b.r - a.r) * t, a.g + (b.g - a.g) * t, a.b + (b.b - a.b) * t, a.a + (b.a - a.a) * t);

        public static Color32 Lerp(Color32 a, Color32 b, float t)
        {
            t = Clamp01(t);
            return new Color32
            {
                r = (byte)(a.r + (b.r - a.r) * t),
                g = (byte)(a.g + (b.g - a.g) * t),
                b = (byte)(a.b + (b.b - a.b) * t),
                a = (byte)(a.a + (b.a - a.a) * t),
            };
        }

        public static Color32 LerpUnclamped(Color32 a, Color32 b, float t) => new Color32
        {
            r = (byte)(a.r + (b.r - a.r) * t),
            g = (byte)(a.g + (b.g - a.g) * t),
            b = (byte)(a.b + (b.b - a.b) * t),
            a = (byte)(a.a + (b.a - a.a) * t),
        };

        // ---- Quaternion (identity only; the rest stays native) ---------------------------------

        public static readonly Quaternion QuaternionIdentity = new Quaternion { x = 0f, y = 0f, z = 0f, w = 1f };

        // ---- Matrix4x4 (transforming points and vectors; building one stays native) -----------

        public static readonly Matrix4x4 Matrix4x4Identity = new Matrix4x4 { m00 = 1f, m11 = 1f, m22 = 1f, m33 = 1f };

        public static Vector3 MultiplyVector(Matrix4x4 m, Vector3 v) => V3(
            m.m00 * v.x + m.m01 * v.y + m.m02 * v.z,
            m.m10 * v.x + m.m11 * v.y + m.m12 * v.z,
            m.m20 * v.x + m.m21 * v.y + m.m22 * v.z);

        public static Vector3 MultiplyPoint3x4(Matrix4x4 m, Vector3 p) => V3(
            m.m00 * p.x + m.m01 * p.y + m.m02 * p.z + m.m03,
            m.m10 * p.x + m.m11 * p.y + m.m12 * p.z + m.m13,
            m.m20 * p.x + m.m21 * p.y + m.m22 * p.z + m.m23);

        public static Vector3 MultiplyPoint(Matrix4x4 m, Vector3 p)
        {
            float x = m.m00 * p.x + m.m01 * p.y + m.m02 * p.z + m.m03;
            float y = m.m10 * p.x + m.m11 * p.y + m.m12 * p.z + m.m13;
            float z = m.m20 * p.x + m.m21 * p.y + m.m22 * p.z + m.m23;
            float w = 1f / (m.m30 * p.x + m.m31 * p.y + m.m32 * p.z + m.m33);
            return V3(x * w, y * w, z * w);
        }

        // ---- Rect ------------------------------------------------------------------------------

        public static readonly Rect RectZero = new Rect { m_XMin = 0f, m_YMin = 0f, m_Width = 0f, m_Height = 0f };

        public static Rect MinMaxRect(float xmin, float ymin, float xmax, float ymax) =>
            new Rect { m_XMin = xmin, m_YMin = ymin, m_Width = xmax - xmin, m_Height = ymax - ymin };
        public static float X(Rect r) => r.m_XMin;
        public static float Y(Rect r) => r.m_YMin;
        public static float Width(Rect r) => r.m_Width;
        public static float Height(Rect r) => r.m_Height;
        public static float XMin(Rect r) => r.m_XMin;
        public static float YMin(Rect r) => r.m_YMin;
        public static float XMax(Rect r) => r.m_Width + r.m_XMin;
        public static float YMax(Rect r) => r.m_Height + r.m_YMin;
        public static Vector2 Position(Rect r) => V2(r.m_XMin, r.m_YMin);
        public static Vector2 Center(Rect r) => V2(r.m_XMin + r.m_Width / 2f, r.m_YMin + r.m_Height / 2f);
        public static Vector2 Size(Rect r) => V2(r.m_Width, r.m_Height);
        public static Vector2 Min(Rect r) => V2(r.m_XMin, r.m_YMin);
        public static Vector2 Max(Rect r) => V2(XMax(r), YMax(r));

        public static bool Contains(Rect r, Vector2 point) =>
            point.x >= XMin(r) && point.x < XMax(r) && point.y >= YMin(r) && point.y < YMax(r);

        public static bool Contains(Rect r, Vector3 point) =>
            point.x >= XMin(r) && point.x < XMax(r) && point.y >= YMin(r) && point.y < YMax(r);

        public static bool Overlaps(Rect r, Rect other) =>
            XMax(other) > XMin(r) && XMin(other) < XMax(r) && YMax(other) > YMin(r) && YMin(other) < YMax(r);

        public static bool Eq(Rect lhs, Rect rhs) =>
            lhs.m_XMin == rhs.m_XMin && lhs.m_YMin == rhs.m_YMin && lhs.m_Width == rhs.m_Width && lhs.m_Height == rhs.m_Height;

        public static bool Neq(Rect lhs, Rect rhs) => !Eq(lhs, rhs);

        // ---- Bounds ----------------------------------------------------------------------------

        public static Vector3 Center(Bounds b) => b.m_Center;
        public static Vector3 Extents(Bounds b) => b.m_Extents;
        public static Vector3 Size(Bounds b) => Mul(b.m_Extents, 2f);
        public static Vector3 Min(Bounds b) => Sub(b.m_Center, b.m_Extents);
        public static Vector3 Max(Bounds b) => Add(b.m_Center, b.m_Extents);
    }
}

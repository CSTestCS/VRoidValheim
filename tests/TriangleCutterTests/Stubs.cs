namespace UnityEngine {
public struct Vector2 { public float x, y; public Vector2(float x, float y){this.x=x;this.y=y;}
 public static Vector2 operator +(Vector2 a, Vector2 b)=>new Vector2(a.x+b.x,a.y+b.y);
 public static Vector2 operator -(Vector2 a, Vector2 b)=>new Vector2(a.x-b.x,a.y-b.y);
 public static Vector2 operator *(Vector2 a, float f)=>new Vector2(a.x*f,a.y*f);
 public static Vector2 operator /(Vector2 a, float f)=>new Vector2(a.x/f,a.y/f);
 public static Vector2 Scale(Vector2 a, Vector2 b)=>new Vector2(a.x*b.x,a.y*b.y);
 public float magnitude => (float)System.Math.Sqrt(x*x+y*y); }
public struct Color32 { public byte r,g,b,a; public Color32(byte r,byte g,byte b,byte a){this.r=r;this.g=g;this.b=b;this.a=a;} }
public static class Mathf { public static float Max(float a,float b)=>a>b?a:b; public static int Clamp(int v,int lo,int hi)=>v<lo?lo:v>hi?hi:v; public static int CeilToInt(float f)=>(int)System.Math.Ceiling(f); }
}

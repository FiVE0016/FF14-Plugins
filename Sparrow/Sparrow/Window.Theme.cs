using System.Numerics;
using Dalamud.Bindings.ImGui;
using LocalToolkit.Styling;

namespace Sparrow;

public sealed partial class Plugin
{
    private readonly UiColorEditor colors = new();
    private static readonly SuiteColors WindowColors = new(0xFFB854, 0x4F2D17, 0xB0742A);
    private static Vector4 Amber => WindowColors.Accent;
    private static Vector4 Muted => SuiteColors.Muted;
    private static uint AccentInk => UiPaint.Pack(Amber);
    private static uint MutedInk => SuiteColors.MutedInk;
    private static uint TitleInk => SuiteColors.TitleInk;
    private static uint EdgeInk => SuiteColors.Rule;
    private static uint TextInk => SuiteColors.TextInk;
    private static readonly string BuildLabel = "v" + typeof(Plugin).Assembly.GetName().Version;
    private static Vector2 Pixel(Vector2 p) => new(MathF.Round(p.X),MathF.Round(p.Y));
    private static void Label(Vector2 p,string text,uint ink,float align=0)
    {
        var size=ImGui.CalcTextSize(text);
        ImGui.GetWindowDrawList().AddText(Pixel(p-new Vector2(size.X*align,size.Y*.5f)),ink,text);
    }

    private static void Emblem(Vector2 c,float r)
    {
        var d=ImGui.GetWindowDrawList();
        d.AddCircleFilled(c,r,0xff191512,40);
        d.AddCircle(c,r,AccentInk,40,Math.Max(1,r*.065f));
        d.AddTriangleFilled(c+new Vector2(-.83f,-.13f)*r,c+new Vector2(.62f,-.53f)*r,
            c+new Vector2(.06f,.04f)*r,AccentInk);
        d.AddTriangleFilled(c+new Vector2(-.28f,.20f)*r,c+new Vector2(.62f,-.17f)*r,
            c+new Vector2(.24f,.47f)*r,UiPaint.Ink(UiPart.Decoration,0xff428cdd));
    }

    private static void Glyph(Panel item,Vector2 c,float em,uint ink)
    {
        var d=ImGui.GetWindowDrawList();
        var width = SuiteUi.IconStroke(ImGui.GetFontSize());
        Vector2 P(float x,float y)=>c+new Vector2(x,y)*em;
        void Stroke(float x,float y,float u,float v)=>d.AddLine(P(x,y),P(u,v),ink,width);
        switch(item)
        {
            case Panel.Navigation:
                d.AddCircle(P(-.35f,.32f),.12f*em,ink,16,width);
                d.AddCircle(P(.35f,-.32f),.12f*em,ink,16,width);
                d.AddBezierCubic(P(-.35f,.2f),P(-.32f,-.49f),P(.32f,.49f),P(.35f,-.2f),ink,width);
                break;
            case Panel.Review:
                d.AddCircle(c,.47f*em,ink,32,width);
                d.AddTriangleFilled(P(-.1f,-.19f),P(.21f,0),P(-.1f,.19f),ink);
                break;
            case Panel.Settings:
                for(int i=-1;i<=1;i++)
                {
                    var x=i==0?-.18f:.16f;
                    var y=i*.35f;
                    Stroke(-.46f,y,x-.10f,y);
                    Stroke(x+.10f,y,.46f,y);
                    d.AddCircle(P(x,y),em*.10f,ink,14,width);
                }
                break;
            case Panel.Manual:
                for(int side=-1;side<=1;side+=2)
                {
                    Stroke(0,-.32f,side*.45f,-.43f); Stroke(0,.43f,side*.45f,.32f);
                    Stroke(side*.45f,-.43f,side*.45f,.32f);
                }
                Stroke(0,-.32f,0,.43f);
                break;
        }
    }

    private static void Section(string text) => SuiteUi.Section(text, Amber, EdgeInk);

    private static bool Switch(string text,ref bool value) =>
        SuiteUi.Toggle(text, ref value, Amber, WindowColors.ToggleOn, SuiteColors.ToggleOff, "##toggle" + text);
}

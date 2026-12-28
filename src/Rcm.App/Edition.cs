namespace Rcm.App;

/// <summary>Community is for one person. Pro adds what people need to work together. The security is the same in both.</summary>
internal static partial class Edition
{
    /// <summary>The setup file is one program for both: without a licence it is Community. A copy from the public source is always Community.</summary>
    public static bool IsPro => Read();

    /// <summary>With a licence, Pro says which one: Pro Business, Pro Enterprise or Pro trial.</summary>
    public static string Name { get { var name = "Community"; SetName(ref name); return name; } }

    private static bool Read()
    {
        var pro = false;
        SetPro(ref pro);
        return pro;
    }

    static partial void SetPro(ref bool pro);
    static partial void SetName(ref string name);
}

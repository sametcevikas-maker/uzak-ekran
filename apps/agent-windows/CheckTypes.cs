using System;
using System.Reflection;

var asm = Assembly.LoadFile(@"C:\Users\samet\.nuget\packages\sipsorcerymedia.encoders\10.0.4\lib\netstandard2.0\SIPSorceryMedia.Encoders.dll");
foreach (var t in asm.GetTypes())
{
    if (t.Name.Contains("Video") || t.Name.Contains("Encoder") || t.Name.Contains("Output"))
    {
        Console.WriteLine($"{t.FullName}");
    }
}

var asm2 = Assembly.LoadFile(@"C:\Users\samet\.nuget\packages\sipsorcerymedia.abstractions\8.0.12\lib\netstandard2.0\SIPSorceryMedia.Abstractions.dll");
foreach (var t in asm2.GetTypes())
{
    if (t.Name.Contains("Video") || t.Name.Contains("Encoder") || t.Name.Contains("Output") || t.Name.Contains("IVideo"))
    {
        Console.WriteLine($"ABSTRACT: {t.FullName}");
    }
}

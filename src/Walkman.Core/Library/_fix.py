import pathlib
p = pathlib.Path("TrackInfo.cs")
s = p.read_text(encoding="utf-8")
s = s.replace("public Cassette.Codec Codec =>", "public Walkman.Core.Cassette.Codec Codec =>")
s = s.replace("public Cassette.Container Container =>", "public Walkman.Core.Cassette.Container Container =>")
s = s.replace("if (Codec == Cassette.Codec.Dsd)", "if (Codec == Walkman.Core.Cassette.Codec.Dsd)")
s = s.replace("public Cassette.CassetteDecision Cassette => Cassette.CassetteChoice.Choose(",
              "public Walkman.Core.Cassette.CassetteDecision Decision => Walkman.Core.Cassette.CassetteChoice.Choose(")
s = s.replace("public static Cassette.Codec DetectCodec", "public static Walkman.Core.Cassette.Codec DetectCodec")
s = s.replace("return ext switch", "return ext switch")
s = s.replace("Cassette.Codec.", "Walkman.Core.Cassette.Codec.")
s = s.replace("public static Cassette.Container DetectContainer", "public static Walkman.Core.Cassette.Container DetectContainer")
s = s.replace("= .aifc . ? Cassette.Container.Aiff : Cassette.Container.Other", "")
s = s.replace("return ext is \".aiff\" or \".aif\" or \".aifc\" ? Cassette.Container.Aiff : Cassette.Container.Other;",
              "return ext is \".aiff\" or \".aif\" or \".aifc\" ? Walkman.Core.Cassette.Container.Aiff : Walkman.Core.Cassette.Container.Other;")
p.write_text(s, encoding="utf-8")
print("ok")

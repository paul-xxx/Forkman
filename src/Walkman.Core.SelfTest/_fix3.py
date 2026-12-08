import pathlib
p = pathlib.Path("Program.cs")
s = p.read_text(encoding="utf-8")
s = s.replace(".Cassette.Kind", ".Decision.Kind").replace(".Cassette.Reason", ".Decision.Reason")
p.write_text(s, encoding="utf-8")
print("ok")

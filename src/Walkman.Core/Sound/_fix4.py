import pathlib, re
p = pathlib.Path("VinylProcessor.cs")
s = p.read_text(encoding="utf-8")
s = s.replace('int typeCol = col(bank + "_iir2_type" + suffix);', 'int typeCol = col(new[] { bank + "_iir2_type" + suffix });')
s = s.replace('int orderCol = col(bank + "_iir2_order" + suffix);', 'int orderCol = col(new[] { bank + "_iir2_order" + suffix });')
s = s.replace('int fcCol = col(bank + "_iir2_fc" + suffix);', 'int fcCol = col(new[] { bank + "_iir2_fc" + suffix });')
s = s.replace('int gainCol = col("f_" + bank + "_iir2_gain" + suffix, bank + "_iir2_gain" + suffix);',
              'int gainCol = col(new[] { "f_" + bank + "_iir2_gain" + suffix, bank + "_iir2_gain" + suffix });')
s = s.replace('int qCol = col("f_" + bank + "_iir2_qval" + suffix, bank + "_iir2_q" + suffix);',
              'int qCol = col(new[] { "f_" + bank + "_iir2_qval" + suffix, bank + "_iir2_q" + suffix });')
p.write_text(s, encoding="utf-8")
print("ok")

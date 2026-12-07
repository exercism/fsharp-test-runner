#!/usr/bin/env python3
"""Writes src/Fsc/rd.xml, the list of printf helpers that the native compiler build has to include.

FSharp.Core builds its printf helpers by reflection at run time, one per combination of
argument types. A natively compiled program holds only the code compiled ahead of time,
so the build has to be told which combinations to include. The compiler's normal path
only formats 16-bit version numbers. The other combinations here are a safety margin.
If the compiler still meets one that is missing, it fails, and the runner compiles the
solution itself."""
import itertools
from pathlib import Path

TYPES = ["System.Object", "System.Int32", "System.UInt16", "System.Int64", "System.Char", "System.Boolean", "System.Byte", "System.Double"]
# name -> (number of argument types, whether a "rest of the format" type follows)
METHODS = {
    "CaptureFinal1": (1, False), "CaptureFinal2": (2, False), "CaptureFinal3": (3, False),
    "Capture1": (1, True), "Capture2": (2, True), "Capture3": (3, True), "CaptureLittleA": (1, True),
    "OneStepWithArg": (1, False), "TwoStepWithArg": (2, False),
}
SPEC = ("Microsoft.FSharp.Core.PrintfImpl+Specializations`3[[Microsoft.FSharp.Core.Unit, FSharp.Core],"
        "[System.String, System.Private.CoreLib],[System.String, System.Private.CoreLib]]")

out = [
    '<?xml version="1.0" encoding="utf-8"?>',
    "<!-- scripts/gen-rdxml.py writes this file, and explains what it is for. -->",
    '<Directives xmlns="http://schemas.microsoft.com/netfx/2013/01/metadata">',
    " <Application>",
    '  <Assembly Name="FSharp.Core">',
    f'   <Type Name="{SPEC}" Dynamic="Required All">',
]
for name, (count, tail) in METHODS.items():
    for combo in itertools.product(TYPES, repeat=count):
        args = list(combo) + (["System.Object"] if tail else [])
        generic = "".join(f'<GenericArgument Name="{a}, System.Private.CoreLib" />' for a in args)
        out.append(f'    <Method Name="{name}" Dynamic="Required">{generic}</Method>')
out.append("   </Type>")
# The compiler's error messages take their arguments through functions built by reflection.
for domain in TYPES:
    out.append(
        '   <Type Name="Microsoft.FSharp.Reflection.DynamicFunction`2[['
        + domain
        + ', System.Private.CoreLib],[System.Object, System.Private.CoreLib]]" Dynamic="Required All" />'
    )
out += ["  </Assembly>", " </Application>", "</Directives>"]

target = Path(__file__).resolve().parent.parent / "src/Fsc/rd.xml"
target.write_text("\n".join(out) + "\n")
print(f"wrote {target} ({len(out)} lines)")

# Builds the pretend headset (PretendXr.cs) into <out>\openxr_loader.dll + PretendXr.dll:  make.ps1 <out folder>
# C# can't export functions for a P/Invoke, but .NET's own assembler can: PretendXr.dll holds the code, and a small
# openxr_loader.dll made here with ilasm exports each of its functions and passes the call on. Nothing extra to install.
param([Parameter(Mandatory = $true)][string]$Out)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = 'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe'
$ilasm = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\ilasm.exe"
New-Item -ItemType Directory -Force $Out | Out-Null
$dll = Join-Path $Out 'PretendXr.dll'
& $csc /nologo /target:library /unsafe+ /platform:x64 /optimize+ /reference:System.Drawing.dll "/out:$dll" (Join-Path $here 'PretendXr.cs')
if ($LASTEXITCODE -ne 0) { throw 'csc failed' }
$type = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($dll)).GetType('PretendXr')
$il = @{ 'System.Int32' = 'int32'; 'System.UInt32' = 'unsigned int32'; 'System.Int64' = 'int64'; 'System.UInt64' = 'unsigned int64'; 'System.IntPtr' = 'native int' }
$methods = @($type.GetMethods('Public,Static') | Where-Object { $_.DeclaringType -eq $type })
$text = New-Object Text.StringBuilder
[void]$text.AppendLine('.assembly extern mscorlib { .publickeytoken = (B7 7A 5C 56 19 34 E0 89) .ver 4:0:0:0 }')
[void]$text.AppendLine('.assembly extern PretendXr { .ver 0:0:0:0 }')
[void]$text.AppendLine('.assembly openxr_loader { .ver 1:0:0:0 }')
[void]$text.AppendLine('.module openxr_loader.dll')
[void]$text.AppendLine('.corflags 0x00000000')
for ($i = 1; $i -le $methods.Count; $i++) {
	[void]$text.AppendLine(".vtfixup [1] int64 fromunmanaged at VT_$i")
	[void]$text.AppendLine(".data VT_$i = int64(0)")
}
[void]$text.AppendLine('.class public auto ansi abstract sealed Exports extends [mscorlib]System.Object {')
$n = 0
foreach ($m in $methods) {
	$n++
	$types = @($m.GetParameters() | ForEach-Object { $il[$_.ParameterType.FullName] })
	$list = $types -join ', '
	[void]$text.AppendLine("  .method public static int32 modopt([mscorlib]System.Runtime.CompilerServices.CallConvStdcall) $($m.Name)($list) cil managed {")
	[void]$text.AppendLine("    .vtentry $n : 1")
	[void]$text.AppendLine("    .export [$n] as $($m.Name)")
	[void]$text.AppendLine('    .maxstack 12')
	for ($a = 0; $a -lt $types.Count; $a++) { [void]$text.AppendLine("    ldarg.s $a") }
	[void]$text.AppendLine("    call int32 [PretendXr]PretendXr::$($m.Name)($list)")
	[void]$text.AppendLine('    ret')
	[void]$text.AppendLine('  }')
}
[void]$text.AppendLine('}')
$source = Join-Path $Out 'openxr_loader.il'
[IO.File]::WriteAllText($source, $text.ToString())
& $ilasm /nologo /quiet /dll /x64 /pe64 "/output:$(Join-Path $Out 'openxr_loader.dll')" $source
if ($LASTEXITCODE -ne 0) { throw 'ilasm failed' }
Remove-Item $source
"pretend headset built in $Out ($n functions)"

# UTF-8 BOM / CRLF: Windows PowerShell 5.1. Does not patch or build Darner.
[CmdletBinding()]
param(
    [ValidateSet('Menu','Launch','Precompile','Shaders','Warm','Components','Pads','Info','Keys')][string]$Mode='Menu',
    [switch]$Check,[switch]$DryRun,[switch]$LibraryOnly,[switch]$NoPause
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$script:Root=[IO.Path]::GetFullPath($PSScriptRoot).TrimEnd('\')
$script:Utf8=New-Object Text.UTF8Encoding($false)
$script:Schema=Get-Content -LiteralPath (Join-Path $script:Root 'ui\launcher-menu.json') -Raw -Encoding UTF8|ConvertFrom-Json
$script:Config=$null

function Assert-LocalFile([string]$Path){
    $full=[IO.Path]::GetFullPath($Path)
    if(-not $full.StartsWith($script:Root+'\',[StringComparison]::OrdinalIgnoreCase)){throw ('拒绝写入工具目录之外：'+$full)}
    return $full
}
function Initialize-LocalPaths {
    foreach($name in @('cache','data','logs','tmp','downloads','config-backups','profile\Local','profile\Roaming')){
        [void][IO.Directory]::CreateDirectory((Assert-LocalFile (Join-Path $script:Root $name)))
    }
    Set-Location -LiteralPath $script:Root
    $enc=New-Object Text.UTF8Encoding($false)
    [Console]::InputEncoding=$enc;[Console]::OutputEncoding=$enc;$global:OutputEncoding=$enc
}
function New-LauncherConfig {
    return [ordered]@{version=2;gameExe='';shaderJobs=0;pipelineJobs=0;precompileBeforeLaunch=$false}
}
function Load-LauncherConfig {
    $result=New-LauncherConfig;$path=Join-Path $script:Root 'launcher-settings.json'
    if(Test-Path -LiteralPath $path -PathType Leaf){
        $s=Get-Content -LiteralPath $path -Raw -Encoding UTF8|ConvertFrom-Json
        if($s.version -notin 1,2){throw '启动配置版本不受支持。'}
        $result.gameExe=[string]$s.gameExe
        foreach($key in 'shaderJobs','pipelineJobs'){
            if($s.PSObject.Properties.Name -contains $key){
                $n=0;if(-not [int]::TryParse([string]$s.$key,[ref]$n) -or $n -lt 0 -or $n -gt 256){throw ('无效并行度：'+$key)}
                $result[$key]=$n
            }
        }
        if($s.PSObject.Properties.Name -contains 'precompileBeforeLaunch'){
            if($s.precompileBeforeLaunch -isnot [bool]){throw 'precompileBeforeLaunch必须是布尔值。'}
            $result.precompileBeforeLaunch=$s.precompileBeforeLaunch
        }
    }
    return $result
}
function Backup-LocalFile([string]$Path){
    $p=Assert-LocalFile $Path
    if(Test-Path -LiteralPath $p -PathType Leaf){
        $name=[IO.Path]::GetFileName($p)+'.'+(Get-Date -Format 'yyyyMMdd-HHmmss-fff')+'.'+[guid]::NewGuid().ToString('N').Substring(0,6)+'.bak'
        Copy-Item -LiteralPath $p -Destination (Assert-LocalFile (Join-Path $script:Root ('config-backups\'+$name)))
    }
}
function Write-LocalText([string]$Path,[string]$Text){
    $p=Assert-LocalFile $Path
    $temp=Assert-LocalFile (Join-Path $script:Root ('tmp\write-'+[guid]::NewGuid().ToString('N')+'.tmp'))
    [IO.File]::WriteAllText($temp,$Text,$script:Utf8)
    Move-Item -LiteralPath $temp -Destination $p -Force
}
function Save-LauncherConfig {
    $path=Join-Path $script:Root 'launcher-settings.json';Backup-LocalFile $path
    Write-LocalText $path (($script:Config|ConvertTo-Json -Depth 5)+"`r`n")
}
function Read-GameSettings {
    $values=[ordered]@{};$p=Join-Path $script:Root 'darner-settings.txt'
    if(Test-Path -LiteralPath $p -PathType Leaf){
        foreach($line in [IO.File]::ReadAllLines($p,[Text.Encoding]::UTF8)){
            if($line -match '^\s*(DARNER_[A-Z0-9_]+)\s*=(.*)$'){$values[$matches[1]]=$matches[2].Trim()}
        }
    }
    if (!$values.Contains('DARNER_MENU_INPUT_PROFILE') -and
        (Test-Path -LiteralPath (Join-Path $script:Root 'pc-controls.ini') -PathType Leaf) -and
        (Test-Path -LiteralPath (Join-Path $script:Root 'KeyBindingsPanel.ps1') -PathType Leaf)) {
        $values['DARNER_MENU_INPUT_PROFILE']='pc-native'
    }
    return $values
}
function Get-RunningRuntimes {
    return @(Get-CimInstance Win32_Process|Where-Object{$_.Name -match '^(?i)(darner|darner-input|darner-input-classic|victory|whiplash-nvidia)\.exe$'}|Select-Object ProcessId,Name,ExecutablePath)
}
function Assert-NoRuntime {
    $running=@(Get-RunningRuntimes)
    if($running.Count -gt 0){throw ('请先正常退出游戏和预热进程，再修改配置或预编译。正在运行：'+(($running|ForEach-Object{$_.Name+' PID='+$_.ProcessId})-join ', '))}
}
function Set-GameSettings($Changes){
    Assert-NoRuntime
    $values=Read-GameSettings
    foreach($key in $Changes.Keys){
        if($key -notmatch '^DARNER_[A-Z0-9_]+$'){throw ('无效设置名称：'+$key)}
        if($null -eq $Changes[$key]){if($values.Contains($key)){$values.Remove($key)}}else{
            $v=[string]$Changes[$key]
            if($v.IndexOfAny([char[]]"`r`n`0") -ge 0){throw '设置不能包含换行或NUL。'}
            $values[$key]=$v
        }
    }
    $values['DARNER_MENU_SETTINGS_VERSION']='2'
    $path=Join-Path $script:Root 'darner-settings.txt';Backup-LocalFile $path
    $lines=@('# Darner本地设置，与游戏内F1共用。启动器不使用--set强制覆盖这些选项。')+@($values.Keys|ForEach-Object{$_+'='+$values[$_]})
    Write-LocalText $path (($lines -join "`r`n")+"`r`n")
}
function Test-GameExe([string]$Path){
    return ($Path -and [IO.Path]::IsPathRooted($Path) -and [IO.Path]::GetExtension($Path).Equals('.exe',[StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $Path -PathType Leaf))
}
function Require-Game {
    if(-not(Test-GameExe ([string]$script:Config.gameExe))){throw '请先用菜单8输入现有的游戏EXE完整路径。'}
}
function Set-GameExe {
    Write-Host '输入游戏主程序完整路径（可以拖入）；回车取消。'
    $answer=Read-Host '游戏EXE'
    if(-not $answer){return}
    $path=$answer.Trim().Trim('"')
    if(-not(Test-GameExe $path)){throw '未找到EXE，请使用绝对路径。'}
    $script:Config.gameExe=[IO.Path]::GetFullPath($path);Save-LauncherConfig
    Write-Host '游戏位置已记忆。'
}
function Get-CompileJobs {
    $cpus=[Math]::Max(1,[Environment]::ProcessorCount)
    try{$free=[double](Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory/1MB}catch{$free=12.0}
    # Shader translation is much lighter than one isolated driver pipeline-compiler process.
    $shaderAuto=[Math]::Max(1,[Math]::Min($cpus,[int][Math]::Floor([Math]::Max(1.0,$free-4.0)/0.5)))
    $pipelineAuto=[Math]::Max(1,[Math]::Min(8,[Math]::Min([int][Math]::Floor($cpus*2.0/3.0),[int][Math]::Floor([Math]::Max(2.0,$free-6.0)/2.0))))
    $shader=if($script:Config.shaderJobs -gt 0){[Math]::Min($cpus,[int]$script:Config.shaderJobs)}else{$shaderAuto}
    $pipeline=if($script:Config.pipelineJobs -gt 0){[Math]::Min($cpus,[int]$script:Config.pipelineJobs)}else{$pipelineAuto}
    return [pscustomobject]@{CPUs=$cpus;FreeGiB=[Math]::Round($free,1);Shader=$shader;Pipeline=$pipeline;ManualShader=($script:Config.shaderJobs -gt 0);ManualPipeline=($script:Config.pipelineJobs -gt 0)}
}
function Get-PortableEnvironment {
    $e=[ordered]@{
        DARNER_HOME=$script:Root
        DARNER_CACHE_DIR=(Join-Path $script:Root 'cache')
        DARNER_DATA_DIR=(Join-Path $script:Root 'data')
        DARNER_MENU_FILE=(Join-Path $script:Root 'darner-settings.txt')
        DARNER_STREAMLINE_DIR=(Join-Path $script:Root 'nvidia-sdk\Streamline\bin\x64')
        LOCALAPPDATA=(Join-Path $script:Root 'profile\Local')
        APPDATA=(Join-Path $script:Root 'profile\Roaming')
        USERPROFILE=(Join-Path $script:Root 'profile')
        TEMP=(Join-Path $script:Root 'tmp');TMP=(Join-Path $script:Root 'tmp')
        NO_COLOR='1';RUST_BACKTRACE='1'
    }
    if(Test-GameExe ([string]$script:Config.gameExe)){$e['DARNER_GAME_DIR']=[IO.Path]::GetDirectoryName([string]$script:Config.gameExe)}
    $ffx=Join-Path $script:Root 'amd-fidelityfx'
    if(Test-Path -LiteralPath (Join-Path $ffx 'amd_fidelityfx_loader_dx12.dll')){$e['DARNER_FIDELITYFX_DIR']=$ffx}
    # This upstream switch is read before play loads its settings file. Read the
    # same saved file here and pass only this early switch to the child environment.
    $early=Read-GameSettings
    if($early.Contains('DARNER_UPDATE_CHECK') -and ([string]$early['DARNER_UPDATE_CHECK'] -in '0','1')){$e['DARNER_UPDATE_CHECK']=[string]$early['DARNER_UPDATE_CHECK']}
    return $e
}
function Set-PortableEnvironment {
    # Only this launcher process and its children: no setx, registry or system-wide changes.
    foreach($key in @([Environment]::GetEnvironmentVariables('Process').Keys)){
        if([string]$key -match '^(?i)(DARNER_|VICTORY_|WHIPLASH_)'){[Environment]::SetEnvironmentVariable([string]$key,$null,'Process')}
    }
    $e=Get-PortableEnvironment
    foreach($key in $e.Keys){[Environment]::SetEnvironmentVariable([string]$key,[string]$e[$key],'Process')}
    $config=Join-Path $script:Root 'darner.toml'
    if(Test-Path -LiteralPath $config -PathType Leaf){$env:DARNER_CONFIG=$config}
}
function ConvertTo-NativeArgument([string]$Value){
    if($Value.IndexOfAny([char[]]"`r`n`0") -ge 0){throw '命令参数含有非法控制字符。'}
    $v=[regex]::Replace($Value,'(\\*)"','$1$1\"')
    $v=[regex]::Replace($v,'(\\+)$','$1$1')
    return '"'+$v+'"'
}
function Get-DarnerExecutable {
    $name='darner-input.exe'
    $active=Join-Path $script:Root 'downloads\active-build.json'
    if(Test-Path -LiteralPath $active -PathType Leaf){
        $build=Get-Content -LiteralPath $active -Raw -Encoding UTF8|ConvertFrom-Json
        if($build.PSObject.Properties.Name -contains 'executable'){$name=[string]$build.executable}
        if($name -notin @('darner-input.exe','darner-input-classic.exe')){throw '当前构建记录中的程序名称无效。'}
    }
    return Join-Path $script:Root $name
}
function Get-LaunchPlan([string]$Action){
    $jobs=Get-CompileJobs;$commands=New-Object Collections.Generic.List[object]
    if($Action -in 'Launch','Precompile','Shaders','Warm'){Require-Game}
    $gameDir=if(Test-GameExe ([string]$script:Config.gameExe)){[IO.Path]::GetDirectoryName([string]$script:Config.gameExe)}else{''}
    switch($Action){
        'Launch'{
            $arguments=@('play',[string]$script:Config.gameExe)
            if($script:Config.precompileBeforeLaunch){
                foreach($phase in (Get-LaunchPlan 'Precompile').Commands){$commands.Add($phase)}
            }
            $commands.Add([pscustomobject]@{Name='启动游戏';Arguments=$arguments;Capture=$false})
        }
        'Precompile'{
            $commands.Add([pscustomobject]@{Name='全部着色器';Arguments=@('shaders',$gameDir,'--jobs',[string]$jobs.Shader);Capture=$true})
            # --all is essential: this release otherwise prefers an earlier used-pipeline list.
            # It reuses the shader cache and then also fills the loading/slow pipeline library.
            $commands.Add([pscustomobject]@{Name='全部已知管线与启动管线库';Arguments=@('preload',$gameDir,'--all','--jobs',[string]$jobs.Pipeline);Capture=$true})
        }
        'Shaders'{$commands.Add([pscustomobject]@{Name='全部着色器';Arguments=@('shaders',$gameDir,'--jobs',[string]$jobs.Shader);Capture=$true})}
        'Warm'{$commands.Add([pscustomobject]@{Name='全部已知管线';Arguments=@('warm','--jobs',[string]$jobs.Pipeline);Capture=$true})}
        'Components'{$commands.Add([pscustomobject]@{Name='NVIDIA组件设备检查';Arguments=@('upscaler-check','--device','--output','2560x1440');Capture=$true})}
        'Pads'{$commands.Add([pscustomobject]@{Name='输入设备检测';Arguments=@('pads','--seconds','8');Capture=$true})}
        'Info'{$commands.Add([pscustomobject]@{Name='本地目录检查';Arguments=@('config');Capture=$true})}
        default{throw ('没有此运行模式：'+$Action)}
    }
    return [pscustomobject]@{Action=$Action;Release=$script:Schema.release;Exe=(Get-DarnerExecutable);GameExe=$script:Config.gameExe;Environment=(Get-PortableEnvironment);Jobs=$jobs;Commands=$commands.ToArray();GameSettings=(Read-GameSettings)}
}
function Invoke-DarnerProcess([string[]]$Arguments,[string]$Title,[bool]$Capture=$true,[switch]$Quiet){
    Set-PortableEnvironment
    $exe=Get-DarnerExecutable
    $exeName=[IO.Path]::GetFileName($exe)
    if(-not(Test-Path -LiteralPath $exe -PathType Leaf)){throw ('当前文件夹缺少 '+$exeName+'。')}
    $stem=(Get-Date -Format 'yyyyMMdd-HHmmss-fff')+'-'+$PID+'-'+[guid]::NewGuid().ToString('N').Substring(0,5)
    $log=Assert-LocalFile (Join-Path $script:Root ('logs\launcher-'+$stem+'.log'))
    $nativeLog=Assert-LocalFile (Join-Path $script:Root ('logs\native-'+$stem+'.log'))
    $env:DARNER_LOG_FILE=$nativeLog
    if($Arguments[0] -eq 'upscaler-check'){$env:DARNER_DLSS='1';$env:DARNER_DLSS_MODE='quality';$env:DARNER_FRAMEGEN='1';$env:DARNER_FRAMEGEN_X='2'}
    $psi=New-Object Diagnostics.ProcessStartInfo
    $psi.FileName=$exe;$psi.WorkingDirectory=$script:Root;$psi.UseShellExecute=$false
    $psi.Arguments=($Arguments|ForEach-Object{ConvertTo-NativeArgument ([string]$_)})-join ' '
    $psi.CreateNoWindow=$Capture;$psi.RedirectStandardOutput=$Capture;$psi.RedirectStandardError=$Capture
    if($Capture){$psi.StandardOutputEncoding=$script:Utf8;$psi.StandardErrorEncoding=$script:Utf8}
    $record=[ordered]@{title=$Title;started=(Get-Date -Format o);executable=$exe;arguments=$Arguments;environment=(Get-PortableEnvironment);console_log=$log;native_log=$nativeLog}
    $recordPath=Join-Path $script:Root ('logs\operation-'+$stem+'.json')
    if(-not $Quiet){Write-Host ("`n=== "+$Title+' ===') -ForegroundColor Cyan;Write-Host ('执行：'+$exeName+' '+$psi.Arguments);Write-Host ('日志：'+$log)}
    $proc=New-Object Diagnostics.Process;$proc.StartInfo=$psi;$writer=$null;$started=$false
    try{
        if($Capture){$writer=New-Object IO.StreamWriter($log,$false,$script:Utf8);$writer.AutoFlush=$true}
        [void]$proc.Start();$started=$true;$record['process_id']=$proc.Id
        if($Capture){
            $streams=@([pscustomobject]@{Name='stdout';Reader=$proc.StandardOutput;Task=$proc.StandardOutput.ReadLineAsync()},[pscustomobject]@{Name='stderr';Reader=$proc.StandardError;Task=$proc.StandardError.ReadLineAsync()})
            while(@($streams|Where-Object{$null -ne $_.Task}).Count -gt 0){
                $read=$false
                foreach($s in $streams){
                    if($null -ne $s.Task -and $s.Task.IsCompleted){
                        $line=$s.Task.GetAwaiter().GetResult();$read=$true
                        if($null -eq $line){$s.Task=$null}else{
                            $writer.WriteLine($line);if(-not $Quiet){Write-Host $line}
                            $s.Task=$s.Reader.ReadLineAsync()
                        }
                    }
                }
                if(-not $read){Start-Sleep -Milliseconds 25}
            }
        }
        $proc.WaitForExit();$code=$proc.ExitCode
        $record['exit_code']=$code;$record['finished']=(Get-Date -Format o)
        Write-LocalText $recordPath (($record|ConvertTo-Json -Depth 6)+"`r`n")
        if(-not $Capture){[IO.File]::WriteAllText($log,'游戏本身的完整日志在本目录 darner-play-*.log；本次启动参数见 operation-*.json。',$script:Utf8)}
        if(-not $Quiet){Write-Host ('退出码：'+$code)}
        return [int]$code
    }finally{
        # On Ctrl+C/exception, stop only this action's own offline worker tree.
        # Never leave a hidden pipeline compiler running after the launcher was cancelled.
        if($started -and $Capture -and -not $proc.HasExited){
            try{
                $all=@(Get-CimInstance Win32_Process);$parents=@([int]$proc.Id);$children=@()
                for($depth=0;$depth -lt 8 -and $parents.Count -gt 0;$depth++){
                    $next=@($all|Where-Object{[int]$_.ParentProcessId -in $parents})
                    $children+=@($next);$parents=@($next|ForEach-Object{[int]$_.ProcessId})
                }
                foreach($child in @($children|Sort-Object ProcessId -Descending)){
                    if($child.Name -eq $exeName -and [string]$child.ExecutablePath -ieq $exe){Stop-Process -Id $child.ProcessId -Force -ErrorAction SilentlyContinue}
                }
                if(-not $proc.HasExited){$proc.Kill()}
            }catch{Write-Warning ('中断时无法结束所有编译进程，请检查任务管理器中的 '+$exeName+'。')}
        }
        if($writer){$writer.Dispose()};$proc.Dispose()
    }
}
function Show-CacheState {
    $dir=Join-Path $script:Root 'cache\pipelines'
    $book=Join-Path $dir 'known-pipelines.bin'
    if(-not(Test-Path -LiteralPath $book -PathType Leaf)){
        Write-Host '尚无本版本管线记录。可先编译着色器；先正常进一次游戏，退出后再预编译全部。' -ForegroundColor Yellow
    }else{
        Write-Host ('管线记录已存在：'+[Math]::Round((Get-Item -LiteralPath $book).Length/1MB,1)+' MiB')
    }
    $journal=Join-Path $dir 'warm-done.txt'
    if(Test-Path -LiteralPath $journal -PathType Leaf){
        $made=0;$refused=0
        foreach($line in [IO.File]::ReadLines($journal)){if($line -match '\bmade\b'){$made++}elseif($line -match '\brefused\b'){$refused++}}
        Write-Host ('历史预热记录：成功 '+$made+'；拒绝 '+$refused+'（可能跨版本，仅供参考）。')
    }
}
function Invoke-LauncherAction([string]$Action){
    Assert-NoRuntime
    $plan=Get-LaunchPlan $Action
    $lockPath=Assert-LocalFile (Join-Path $script:Root 'tmp\launcher-operation.lock');$lock=$null
    try{
        $lock=[IO.File]::Open($lockPath,[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
        if($Action -in 'Precompile','Shaders','Warm'){
            Write-Host ('CPU逻辑线程：'+$plan.Jobs.CPUs+'；可用内存：'+$plan.Jobs.FreeGiB+' GiB；着色器线程：'+$plan.Jobs.Shader+'；管线进程：'+$plan.Jobs.Pipeline)
            if($plan.Jobs.ManualPipeline){Write-Host '当前使用手动管线并行度；内存不足请切回自动。' -ForegroundColor Yellow}
            Write-Host '只处理已存在的游戏文件与管线记录，不进入游戏，不录屏、不截图。'
            Write-Host '可以中断；已落盘缓存可复用。请勿同时启动其他版本游戏。'
            Show-CacheState
        }
        if($Action -eq 'Components' -and -not(Test-Path -LiteralPath (Join-Path $script:Root 'nvidia-sdk\Streamline\bin\x64\sl.interposer.dll'))){
            $code=Invoke-DarnerProcess @('get-dlss') '下载NVIDIA官方组件'
            if($code -ne 0){throw 'NVIDIA组件下载失败，详情见本地logs。'}
        }
        foreach($command in $plan.Commands){
            $code=Invoke-DarnerProcess $command.Arguments $command.Name $command.Capture
            if($code -ne 0){throw ('该步骤失败，退出码 '+$code+'；请保留logs，不要清空缓存。')}
        }
        if($Action -in 'Precompile','Shaders','Warm'){Show-CacheState;Write-Host '本次流程完成。未启动游戏；成功、拒绝或仍未知的管线请以日志为准。' -ForegroundColor Green}
    }catch [IO.IOException]{throw ('运行目录被占用或文件读写失败：'+$_.Exception.Message)}finally{if($lock){$lock.Dispose()}}
}
function Get-SettingDisplay($Option,$Values){
    if(-not $Values.Contains([string]$Option.name)){return [string]$Option.default_label}
    $value=[string]$Values[[string]$Option.name]
    foreach($choice in $Option.values){if($null -ne $choice.value -and [string]$choice.value -ceq $value){return [string]$choice.label}}
    if($value -eq ''){return '空值（取消）'};return $value
}
function Edit-OneSetting($Option){
    $values=Read-GameSettings
    Write-Host ("`n"+$Option.label+' ['+$Option.name+']') -ForegroundColor Cyan
    for($i=0;$i -lt $Option.help.Count;$i++){Write-Host (@('作用：','影响：','建议：')[$i]+$Option.help[$i])}
    Write-Host ('当前：'+(Get-SettingDisplay $Option $values))
    for($i=0;$i -lt $Option.values.Count;$i++){Write-Host (($i+1).ToString()+'  '+$Option.values[$i].label)}
    Write-Host ('d 删除此项，恢复 '+$Option.default_label+'；0/回车返回')
    $answer=Read-Host '选择';$changes=[ordered]@{}
    if($answer -eq 'd'){$changes[$Option.name]=$null}elseif(-not $answer -or $answer -eq '0'){return}else{
        $n=0;if(-not[int]::TryParse($answer,[ref]$n) -or $n -lt 1 -or $n -gt $Option.values.Count){throw '选项编号无效。'}
        $changes[$Option.name]=$Option.values[$n-1].value
    }
    $changes['DARNER_MENU_PRESET']='custom'
    Set-GameSettings $changes
    Write-Host '已保存到F1共用配置，下一次启动生效。没有添加命令行强制覆盖。' -ForegroundColor Green
}
function Edit-Settings {
    $skip=@('DARNER_MENU_PRESET','DARNER_MENU_PAGE','DARNER_MENU_KEY_BINDINGS')
    $options=@($script:Schema.items|Where-Object{$_.name -notin $skip})
    while($true){
        $values=Read-GameSettings
        Write-Host "`n=== 本版本F1设置（按数字修改） ===" -ForegroundColor Cyan
        for($i=0;$i -lt $options.Count;$i++){Write-Host ('{0,2}  {1}：{2}' -f ($i+1),$options[$i].label,(Get-SettingDisplay $options[$i] $values))}
        Write-Host '0/回车返回。键位可在启动器「键位绑定」或游戏内 F9 编辑。'
        $answer=Read-Host '选项';if(-not $answer -or $answer -eq '0'){return}
        $n=0;if([int]::TryParse($answer,[ref]$n) -and $n -ge 1 -and $n -le $options.Count){Edit-OneSetting $options[$n-1]}else{Write-Host '编号无效。'}
    }
}
function Set-QuickPreset([int]$Number){
    $changes=[ordered]@{DARNER_MENU_PRESET='custom';DARNER_MENU_CONSOLE='series-x';DARNER_MENU_RES='1440';DARNER_MENU_S_RES='720';DARNER_MENU_DLSS='quality';DARNER_MENU_FRAMEGEN='0';DARNER_MENU_FG_TYPE='dlss';DARNER_MENU_RT='off';DARNER_TEXTURE_QUALITY='high';DARNER_FULLSCREEN='';DARNER_DLSS_PRESET='';DARNER_MENU_FPS='60'}
    switch($Number){
        1{}
        2{$changes.DARNER_MENU_RES='4k';$changes.DARNER_MENU_DLSS='quality'}
        3{$changes.DARNER_MENU_RES='4k';$changes.DARNER_MENU_DLSS='dlaa';$changes.DARNER_DLSS_PRESET='k'}
        4{$changes.DARNER_MENU_FRAMEGEN='2'}
        5{$changes.DARNER_MENU_CONSOLE='series-s';$changes.DARNER_TEXTURE_QUALITY='medium';$changes.DARNER_MENU_RES='1440'}
        default{throw '预设编号无效。'}
    }
    # Preserve controls, existing saves, cache and any unrelated F1 choices.
    Set-GameSettings $changes
}
function Show-Presets {
    Write-Host "`n1 1440P / DLSS质量 / 无插帧（初始稳妥方案）"
    Write-Host '2 4K输出 / DLSS质量 / 无插帧'
    Write-Host '3 4K / DLAA模型K / 无插帧（较占显存）'
    Write-Host '4 1440P / DLSS质量 / DLSS 2倍插帧'
    Write-Host '5 Series S / 720P内部 / DLSS质量 / 无插帧'
    Write-Host '以上均窗口模式、光追关闭、60帧上限。可再用菜单3改全部参数。0返回。'
    $answer=Read-Host '方案';$n=0
    if([int]::TryParse($answer,[ref]$n) -and $n -ge 1 -and $n -le 5){Set-QuickPreset $n;Write-Host '方案已保存。控制设置保持不变。'}
}
function Edit-Input([switch]$Validate) {
    $panel=Join-Path $script:Root 'KeyBindingsPanel.ps1'
    $bindings=Join-Path $script:Root 'pc-controls.ini'
    if(-not(Test-Path -LiteralPath $panel -PathType Leaf)){throw '找不到 PC 原生键位面板。'}
    if(-not(Test-Path -LiteralPath $bindings -PathType Leaf)){throw '找不到 PC 原生键位文件 pc-controls.ini。'}
    $windowsPowerShell=Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $panelArgs=@('-NoLogo','-NoProfile','-STA','-ExecutionPolicy','Bypass','-File',$panel,'-BindingsPath',$bindings,'-ToggleKey','F9')
    if($Validate){$panelArgs+='-Validate'}
    & $windowsPowerShell @panelArgs
    if($LASTEXITCODE -ne 0){throw ('键位面板退出，错误代码 '+$LASTEXITCODE+'。')}
}
function Edit-CompileSettings {
    $current=Get-CompileJobs
    Write-Host ('当前：着色器线程 '+$current.Shader+'；管线进程 '+$current.Pipeline+'；可用内存 '+$current.FreeGiB+' GiB。')
    Write-Host '0表示自动；管线编译单进程可能占用大量内存，建议自动。回车保持不变。'
    foreach($key in 'shaderJobs','pipelineJobs'){
        $label=if($key -eq 'shaderJobs'){'着色器线程'}else{'管线进程'}
        $answer=Read-Host ($label+'（0=自动）')
        if($answer -ne ''){$n=0;if(-not[int]::TryParse($answer,[ref]$n) -or $n -lt 0 -or $n -gt 256){throw '并行度需为0到256。'};$script:Config[$key]=$n}
    }
    $pre=Read-Host '启动前先增量预编译？输入1开启、0关闭，回车保持'
    if($pre -in '0','1'){$script:Config.precompileBeforeLaunch=($pre -eq '1')}
    Save-LauncherConfig
}
function Show-Information {
    $jobs=Get-CompileJobs;$values=Read-GameSettings
    Write-Host ('版本：'+$script:Schema.release+'；源码：'+$script:Schema.upstream_commit.Substring(0,8))
    Write-Host ('工具根目录：'+$script:Root);Write-Host ('游戏EXE：'+$script:Config.gameExe)
    foreach($name in @('DARNER_MENU_RES','DARNER_MENU_DLSS','DARNER_MENU_FRAMEGEN','DARNER_MENU_RT','DARNER_TEXTURE_QUALITY','DARNER_CONTROLS','DARNER_MNK')){
        $option=@($script:Schema.items|Where-Object{$_.name -eq $name})[0]
        Write-Host ($option.label+'：'+(Get-SettingDisplay $option $values))
    }
    Write-Host ('预编译自动并行度：着色器 '+$jobs.Shader+'，管线 '+$jobs.Pipeline+'；可用内存 '+$jobs.FreeGiB+' GiB。')
    Show-CacheState
    Write-Host '游戏内F1可继续调整，F3统计。上游EXE和游戏内菜单仍是英文，中文仅在本启动器。'
}
function Test-Installation {
    $exe=Get-DarnerExecutable;$manifestPath=Join-Path $script:Root 'downloads\active-build.json'
    if(-not(Test-Path -LiteralPath $manifestPath -PathType Leaf)){$manifestPath=Join-Path $script:Root 'downloads\download-manifest.json'}
    $manifest=Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8|ConvertFrom-Json
    $hash=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
    if($hash -cne $manifest.sha256){throw '主程序SHA-256与当前构建/下载记录不一致。'}
    foreach($name in @('preload','shaders','warm','play')){
        $rc=Invoke-DarnerProcess @($name,'--help') ('验证命令 '+$name) $true -Quiet
        if($rc -ne 0){throw ('不支持命令：'+$name)}
    }
    $rc=Invoke-DarnerProcess @('config') '验证便携路径' $true -Quiet
    if($rc -ne 0){throw '本地路径验证失败。'}
    foreach($option in $script:Schema.items){if($option.values.Count -eq 0 -or $option.help.Count -ne 3){throw ('选项清单不完整：'+$option.name)}}
    Write-Host ('安装检查通过：主程序哈希、5组命令/路径、'+$script:Schema.items.Count+'项F1与扩展参数。未启动游戏。') -ForegroundColor Green
}


. (Join-Path $script:Root 'ui\Tui-Bridge.ps1')
if($LibraryOnly){return}
Initialize-LocalPaths;$script:Config=Load-LauncherConfig
if($Mode -eq 'Keys'){Edit-Input -Validate:$Check;return}
if($DryRun){
    $action=if($Mode -eq 'Menu'){'Launch'}else{$Mode}
    Get-LaunchPlan $action|ConvertTo-Json -Depth 10
    return
}
if($Check){Test-Installation;Test-TuiAvailability;return}
if($Mode -ne 'Menu'){
    try{if($Mode -eq 'Info'){Show-Information}else{Invoke-LauncherAction $Mode}}catch{Write-Host ('失败：'+$_.Exception.Message) -ForegroundColor Red;if(-not $NoPause){[void](Read-Host '按回车关闭')};exit 1}
    if(-not $NoPause){[void](Read-Host '按回车关闭')};return
}
try{Show-DarnerTui}catch{
    Write-Host ('TUI启动失败：'+$_.Exception.Message) -ForegroundColor Red
    Write-Host '请在Windows Terminal或传统控制台窗口打开“GTA_VI_Launcher.cmd”，不要通过管道启动交互界面。'
    Write-Host '也可用 GTA_VI_Launcher.cmd -Mode Precompile 等命令模式。错误没有修改游戏配置。'
    if(-not $NoPause){[void](Read-Host '按回车关闭')};exit 1
}

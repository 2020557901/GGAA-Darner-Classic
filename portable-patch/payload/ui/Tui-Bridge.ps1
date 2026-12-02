# Data/persistence bridge. UI never launches an executable itself.
function Initialize-TuiRuntime {
    if(-not('DarnerTui.App' -as [type])){
        $env:TEMP=Join-Path $script:Root 'tmp';$env:TMP=$env:TEMP
        $code=[IO.File]::ReadAllText((Join-Path $script:Root 'ui\ConsoleTui.cs'),[Text.Encoding]::UTF8)
        Add-Type -TypeDefinition $code -Language CSharp -ReferencedAssemblies @('System.Web.Extensions.dll','System.Core.dll')
    }
}
function Read-BindingSettings {
    $result=[ordered]@{};$file=Join-Path $script:Root 'bindings.ini'
    if(Test-Path -LiteralPath $file){foreach($line in [IO.File]::ReadAllLines($file,[Text.Encoding]::UTF8)){if($line -match '^\s*([A-Za-z][A-Za-z0-9_]*)\s*=\s*(.*?)\s*$'){$result[$matches[1]]=$matches[2]}}}
    return $result
}
function Write-BindingSettings($Changes){
    $path=Join-Path $script:Root 'bindings.ini';$current=Read-BindingSettings
    foreach($p in $Changes.PSObject.Properties){
        if($p.Name -notmatch '^[A-Za-z][A-Za-z0-9_]*$'){throw '非法绑定名称。'}
        if($null -eq $p.Value){if($p.Name -eq 'Sensitivity'){throw '灵敏度不能删除。'};if($current.Contains($p.Name)){$current.Remove($p.Name)};continue}
        $v=[string]$p.Value;if($v.IndexOfAny([char[]]"`r`n`0") -ge 0){throw '绑定包含非法控制字符。'}
        if($p.Name -ne 'Sensitivity'){
            $validNames=@('MOUSE1','MOUSE2','MOUSE3','MOUSE4','MOUSE5','WHEELUP','WHEELDOWN','BACKSPACE','TAB','ENTER','SHIFT','CTRL','ALT','ESC','SPACE','LEFT','UP','RIGHT','DOWN')
            foreach($key in $v.Split(',')){
                $k=$key.Trim().ToUpperInvariant();$vk=0
                $valid=$k -match '^[A-Z0-9]$' -or $k -in $validNames
                if(-not $valid -and $k.StartsWith('0X')){$valid=[int]::TryParse($k.Substring(2),[Globalization.NumberStyles]::HexNumber,[Globalization.CultureInfo]::InvariantCulture,[ref]$vk) -and $vk -gt 0 -and $vk -lt 255}
                if(-not $valid){throw ('上游不支持的按键名：'+$key+'；请使用键名或0x键码。')}
            }
        }
        if($p.Name -eq 'Sensitivity'){$n=0.0;if(-not[double]::TryParse($v,[Globalization.NumberStyles]::Float,[Globalization.CultureInfo]::InvariantCulture,[ref]$n) -or $n -le 0 -or $n -gt 10){throw '灵敏度需大于0且不超过10。'}}
        $current[$p.Name]=$v
    }
    Backup-LocalFile $path
    $lines=@('# Darner keyboard/mouse bindings. Written by the portable TUI.','# Multiple buttons: comma-separated; left Shift=0xA0, left Ctrl=0xA2.')+@($current.Keys|ForEach-Object{$_+' = '+$current[$_]})
    Write-LocalText $path (($lines -join "`r`n")+"`r`n")
}
function New-TuiModel([string]$Message='', $Resume=$null){
    $cfg=Load-LauncherConfig;$script:Config=$cfg
    $state=[ordered]@{root=$script:Root;release=$script:Schema.release;commit=$script:Schema.upstream_commit;items=@($script:Schema.items);game=(Read-GameSettings);launcher=$cfg;bindings=(Read-BindingSettings);jobs=(Get-CompileJobs);message=$Message;resume=$Resume}
    return ($state|ConvertTo-Json -Depth 14 -Compress)
}
function Save-TuiChanges($Result){
    Assert-NoRuntime
    $files=@('darner-settings.txt','launcher-settings.json','bindings.ini');$original=@{}
    foreach($name in $files){$f=Join-Path $script:Root $name;$original[$name]=if(Test-Path -LiteralPath $f){[IO.File]::ReadAllBytes($f)}else{$null}}
    # Validate everything before any file changes. Read current disk config to merge only edited keys.
    $cfg=Load-LauncherConfig
    foreach($p in $Result.launcherChanges.PSObject.Properties){
        switch($p.Name){
            'gameExe'{if(-not(Test-GameExe ([string]$p.Value))){throw '游戏EXE位置无效。'};$cfg.gameExe=[IO.Path]::GetFullPath([string]$p.Value)}
            {$_ -in 'shaderJobs','pipelineJobs'}{$n=0;if(-not[int]::TryParse([string]$p.Value,[ref]$n) -or $n -lt 0 -or $n -gt 256){throw '编译并行度无效。'};$cfg[$p.Name]=$n}
            'precompileBeforeLaunch'{if($p.Value -isnot [bool]){throw '启动前预编译需为布尔值。'};$cfg.precompileBeforeLaunch=$p.Value}
            default{throw ('不支持的启动器配置：'+$p.Name)}
        }
    }
    $gameChanges=[ordered]@{}
    $protected=@('DARNER_HOME','DARNER_CACHE_DIR','DARNER_DATA_DIR','DARNER_CONFIG','DARNER_GAME_DIR','DARNER_MENU_FILE','DARNER_MENU_PLAY','DARNER_MENU_ARGS','DARNER_LOG_FILE','DARNER_STREAMLINE_DIR','DARNER_FIDELITYFX_DIR','DARNER_MNK_BINDINGS','DARNER_GGAA_BINDINGS','DARNER_KEY_PANEL','DARNER_PC_INPUT')
    foreach($p in $Result.gameChanges.PSObject.Properties){
        if($p.Name -notmatch '^DARNER_[A-Z0-9_]+$' -or $p.Name -in $protected){throw ('禁止覆盖便携路径/启动指令：'+$p.Name)}
        if($null -ne $p.Value -and ([string]$p.Value).IndexOfAny([char[]]"`r`n`0") -ge 0){throw '配置含非法控制字符。'}
        $gameChanges[$p.Name]=$p.Value
    }
    # Validate incompatible experimental paths before writing any file.
    $merged=Read-GameSettings
    foreach($key in $gameChanges.Keys){if($null -eq $gameChanges[$key]){if($merged.Contains($key)){$merged.Remove($key)}}else{$merged[$key]=$gameChanges[$key]}}
    $split=if($merged.Contains('DARNER_SUBMIT_SPLIT')){[string]$merged['DARNER_SUBMIT_SPLIT']}else{'0'}
    $sent=if($merged.Contains('DARNER_PRESENT_SENT')){[string]$merged['DARNER_PRESENT_SENT']}else{'0'}
    if($split -in '1','2' -and $sent -eq '1'){throw '提交线程拆分与提交线程执行插帧呈现不能同时开启；请关闭其中一项后再保存或启动。'}
    try{
        if($gameChanges.Count -gt 0){Set-GameSettings $gameChanges}
        if(@($Result.launcherChanges.PSObject.Properties).Count -gt 0){$script:Config=$cfg;Save-LauncherConfig}
        if(@($Result.bindingChanges.PSObject.Properties).Count -gt 0){Write-BindingSettings $Result.bindingChanges}
    }catch{
        # Roll back only these exact config files. Never touch caches or saves.
        foreach($name in $files){$path=Assert-LocalFile (Join-Path $script:Root $name);if($null -ne $original[$name]){[IO.File]::WriteAllBytes($path,$original[$name])}elseif(Test-Path -LiteralPath $path -PathType Leaf){Remove-Item -LiteralPath $path -Force}}
        throw
    }
    $script:Config=Load-LauncherConfig
}
function Test-TuiAvailability {
    Initialize-TuiRuntime
    $model=New-TuiModel
    $report=[DarnerTui.App]::SelfTest($model)
    if(-not $report.StartsWith('PASS')){throw $report}
    Write-Host $report -ForegroundColor Green
}
function Show-DarnerTui {
    Initialize-TuiRuntime
    $resume=$null;$message='输入方案与画质写入 darner-settings.txt，和 F1 共用。'
    while($true){
        $model=New-TuiModel $message $resume
        $result=[DarnerTui.App]::Run($model)|ConvertFrom-Json
        $resume=$result.resume;$action=[string]$result.action
        if($action -eq 'Exit'){return}
        try{
            if($action -eq 'EditPcBindings'){
                $resume|Add-Member -NotePropertyName draftGame -NotePropertyValue $result.gameChanges -Force
                $resume|Add-Member -NotePropertyName draftLauncher -NotePropertyValue $result.launcherChanges -Force
                $resume|Add-Member -NotePropertyName draftBindings -NotePropertyValue $result.bindingChanges -Force
                Edit-Input
                $message='已重新读取 PC 原生键位。游戏运行时按 F9 可即时更新。'
                continue
            }
            Save-TuiChanges $result
            $resume=$result.resume
            if($action -eq 'SaveExit'){return}
            if($action -eq 'Save'){$message='配置已保存；游戏F1与本界面共用，启动时不附加画质或输入参数。';continue}
            if($action -eq 'Reload'){$message='已重新读取磁盘配置。';continue}
            if($action -in 'Launch','Precompile','Shaders','Warm','Components','Pads'){
                Invoke-LauncherAction $action
                $message='上一次操作结束。已重新载入F1配置；完整输出保存在logs。'
                [void](Read-Host '按回车返回TUI')
            }
        }catch{
            # Retain drafts when saving failed, but never start the title after such a failure.
            $resume|Add-Member -NotePropertyName draftGame -NotePropertyValue $result.gameChanges -Force
            $resume|Add-Member -NotePropertyName draftLauncher -NotePropertyValue $result.launcherChanges -Force
            $resume|Add-Member -NotePropertyName draftBindings -NotePropertyValue $result.bindingChanges -Force
            $message='未执行操作：'+$_.Exception.Message
        }
    }
}

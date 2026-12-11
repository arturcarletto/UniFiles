param([string]$SmokeDirectory = (Join-Path $PSScriptRoot 'Smoke/bin/Release/net10.0-windows10.0.19041.0'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.IO.Compression.FileSystem
Add-Type @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class UiButton {
    private delegate bool WindowCallback(IntPtr handle, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, WindowCallback callback, IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint process);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint thread, uint target, bool attach);
    [DllImport("user32.dll")] private static extern IntPtr SetActiveWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr handle);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr handle, StringBuilder name, int length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr handle, uint message, IntPtr wParam,
        StringBuilder text, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr handle, uint message, IntPtr wParam,
        string text, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool PostMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);

    private static string WindowClass(IntPtr handle) {
        var name = new StringBuilder(128);
        GetClassName(handle, name, name.Capacity);
        return name.ToString();
    }

    public static IntPtr Dialog(int processId) {
        IntPtr dialog = IntPtr.Zero;
        EnumWindows((handle, data) => {
            uint owner;
            GetWindowThreadProcessId(handle, out owner);
            if (owner != processId || WindowClass(handle) != "#32770") return true;
            dialog = handle;
            return false;
        }, IntPtr.Zero);
        return dialog;
    }

    public static string DialogMessage(IntPtr dialog) {
        string message = "";
        EnumChildWindows(dialog, (handle, data) => {
            if (WindowClass(handle) != "Static") return true;
            var text = new StringBuilder(512);
            IntPtr result;
            SendMessageTimeout(handle, 0x000D, (IntPtr)text.Capacity, text, 2, 300, out result);
            if (text.Length > 0) message += text + " ";
            return true;
        }, IntPtr.Zero);
        return message;
    }

    public static bool SelectFile(IntPtr dialog, string path) {
        IntPtr editor = IntPtr.Zero, button = IntPtr.Zero;
        EnumChildWindows(dialog, (handle, data) => {
            int id = GetDlgCtrlID(handle);
            if ((id == 1148 || id == 1152 || id == 1001) && WindowClass(handle) == "Edit") editor = handle;
            if (id == 1 && WindowClass(handle) == "Button") button = handle;
            return editor == IntPtr.Zero || button == IntPtr.Zero;
        }, IntPtr.Zero);
        if (editor == IntPtr.Zero || button == IntPtr.Zero) return false;
        IntPtr result;
        if (SendMessageTimeout(editor, 0x000C, IntPtr.Zero, path, 2, 3000, out result) == IntPtr.Zero ||
            result == IntPtr.Zero) return false;
        uint owner;
        uint target = GetWindowThreadProcessId(dialog, out owner), current = GetCurrentThreadId();
        if (!AttachThreadInput(current, target, true)) return false;
        try {
            SetActiveWindow(dialog);
            return SendMessageTimeout(button, 0x00F5, IntPtr.Zero, (string)null, 2, 3000, out result) != IntPtr.Zero;
        } finally { AttachThreadInput(current, target, false); }
    }
}
'@
$root = Split-Path -Parent $PSScriptRoot
$archive = Join-Path $root 'UniFiles-Windows.zip'
$evidence = Join-Path $root 'test-results'
$work = (New-Item -ItemType Directory -Path (Join-Path $evidence ('ui-' + [guid]::NewGuid().ToString('N')))).FullName
$exe = Join-Path $work 'UniFiles.exe'
$app = $null
$element = [Windows.Automation.AutomationElement]
$descendants = [Windows.Automation.TreeScope]::Descendants

function Wait-For([scriptblock]$Probe, [string]$Description) {
    $deadline = [DateTime]::UtcNow.AddSeconds(35)
    do {
        $result = & $Probe
        if ($result) { return $result }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Tempo excedido: $Description"
}

function Find-ByName($Parent, [string]$Name) {
    $Parent.FindFirst($descendants, [Windows.Automation.PropertyCondition]::new($element::NameProperty, $Name))
}

function Invoke-Button($Parent, [string]$Name) {
    $button = Wait-For { Find-ByName $Parent $Name } $Name
    if (-not [UiButton]::PostMessage([IntPtr]$button.Current.NativeWindowHandle, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)) {
        throw "Falha ao acionar $Name."
    }
}

function Get-FileDialog {
    Wait-For {
        $handle = [UiButton]::Dialog($app.Id)
        if ($handle -ne [IntPtr]::Zero) { $handle }
    } 'seletor de arquivo ou pasta'
}

function Choose-Pdfs([string[]]$Paths) {
    $dialog = Wait-For {
        $handle = [UiButton]::Dialog($app.Id)
        if ($handle -ne [IntPtr]::Zero) { $handle }
    } 'seletor de PDF'
    $targetFolder = Split-Path -Parent $Paths[0]
    $folderCondition = [Windows.Automation.PropertyCondition]::new($element::NameProperty, "Endereço: $targetFolder")
    $dialogElement = $element::FromHandle($dialog)
    if (-not $dialogElement.FindFirst($descendants, $folderCondition)) {
        [void](Wait-For { [UiButton]::SelectFile($dialog, "$targetFolder\") } 'entrada da pasta do PDF')
        [void](Wait-For { $dialogElement.FindFirst($descendants, $folderCondition) } 'navegação para a pasta do PDF')
    }
    $names = ($Paths | ForEach-Object { '"' + (Split-Path -Leaf $_) + '"' }) -join ' '
    [void](Wait-For { [UiButton]::SelectFile($dialog, $names) } 'preenchimento do seletor de PDF')
    [void](Wait-For {
        $remaining = [UiButton]::Dialog($app.Id)
        if ($remaining -ne [IntPtr]::Zero -and $remaining -ne $dialog) {
            $message = [UiButton]::DialogMessage($remaining).Trim()
            if ($message) { throw "Seletor recusou o caminho: $message" }
        }
        $remaining -eq [IntPtr]::Zero
    } 'fechamento do seletor')
}

try {
    & (Join-Path $SmokeDirectory 'Smoke.exe') --reduction-ui-fixtures $work
    if ($LASTEXITCODE -ne 0) { throw 'Falha ao gerar os PDFs sintéticos.' }
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try { [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('UniFiles.exe'), $exe) }
    finally { $zip.Dispose() }
    $app = Start-Process -FilePath $exe -PassThru
    $window = Wait-For {
        $app.Refresh()
        if ($app.MainWindowHandle -ne 0) { $element::FromHandle($app.MainWindowHandle) }
    } 'janela do UniFiles'
    if ($window.Current.Name -ne 'UniFiles') { throw 'Titulo inesperado na janela do aplicativo.' }
    $tab = Find-ByName $window 'Reduzir tamanho'
    $tab.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    if (Find-ByName $window 'Gerar cópia não assinada…') { throw 'Botão separado encontrado.' }
    $notice = 'Ao compactar, você autoriza o modo automático, que prioriza preservar texto e qualidade. Se necessário, cria uma cópia visual sem texto selecionável, OCR, links ou campos editáveis. O original é preservado. Confira a cópia antes de enviar.'
    if (-not (Find-ByName $window $notice)) { throw 'Aviso visual ausente no perfil padrão.' }
    $save = 'Reduzir e salvar…'
    $unsigned = Join-Path $work 'campo-vazio.pdf'
    $signed = Join-Path $work 'assinado.pdf'
    $unsignedHash = (Get-FileHash -LiteralPath $unsigned).Hash
    $signedHash = (Get-FileHash -LiteralPath $signed).Hash
    $destination = Join-Path $work 'campo-vazio - reduzido.pdf'

    Invoke-Button $window '＋ Adicionar PDFs…'
    Choose-Pdfs @($unsigned, $signed)
    Invoke-Button $window $save
    $destinationDialog = Get-FileDialog
    [void](Wait-For { [UiButton]::SelectFile($destinationDialog, $work) } 'seleção da pasta de saída')
    [void](Wait-For { [UiButton]::Dialog($app.Id) -ne $destinationDialog } 'fechamento do seletor de pasta')
    $confirmation = Get-FileDialog
    if ([UiButton]::DialogMessage($confirmation) -notlike '*assinatura criptográfica não será preservada*' -or
        [UiButton]::DialogMessage($confirmation) -notlike '*Anexos não serão incluídos*') {
        throw 'Aviso de perda da assinatura ausente.'
    }
    if (-not [UiButton]::PostMessage($confirmation, 0x0111, [IntPtr]6, [IntPtr]::Zero)) {
        throw 'Falha ao confirmar a geração da cópia não assinada.'
    }
    [void](Wait-For { (Find-ByName $window $save).Current.IsEnabled -and (Test-Path -LiteralPath $destination) } 'cópia visual sem nova confirmação')
    $size = (Get-Item -LiteralPath $destination).Length
    if ($size -gt 10000000 -or $size -ge (Get-Item -LiteralPath $unsigned).Length) { throw 'Cópia acima do limite.' }

    $signedOutput = Get-ChildItem -LiteralPath $work -Filter '*COPIA NAO ASSINADA.pdf'
    if ((Test-Path -LiteralPath (Join-Path $work 'assinado - reduzido.pdf')) -or
        @($signedOutput).Count -ne 1 -or $signedOutput.Length -gt 10000000 -or
        $unsignedHash -ne (Get-FileHash -LiteralPath $unsigned).Hash -or
        $signedHash -ne (Get-FileHash -LiteralPath $signed).Hash) { throw 'Saída inesperada ou original alterado.' }

    @("ZIP SHA-256 $((Get-FileHash -LiteralPath $archive).Hash.ToLowerInvariant())",
        "Campo de assinatura vazio, fluxo padrão SED: $((Get-Item -LiteralPath $unsigned).Length) -> $size bytes.",
        "PDF com CMS válido: uma confirmação e cópia não assinada de $($signedOutput.Length) bytes.",
        'Originais confirmados por SHA-256.') | Set-Content -LiteralPath (Join-Path $evidence 'Interface-Reducao.txt') -Encoding UTF8
    @("ZIP SHA-256 $((Get-FileHash -LiteralPath $archive).Hash.ToLowerInvariant())",
        'Janela UniFiles. Fluxo unico e confirmacao especifica para PDF assinado.') |
        Set-Content -LiteralPath (Join-Path $evidence 'Apresentacao.txt') -Encoding UTF8
    Get-Content -LiteralPath (Join-Path $evidence 'Interface-Reducao.txt')
} finally {
    if ($app -and -not $app.HasExited) {
        [void]$app.CloseMainWindow()
        if (-not $app.WaitForExit(3000)) { $app.Kill(); $app.WaitForExit() }
    }
    $resolved = (Resolve-Path -LiteralPath $work).Path
    if ($resolved.StartsWith("$evidence\", [StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetFileName($resolved) -match '^ui-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}

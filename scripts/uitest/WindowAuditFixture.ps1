#requires -Version 5.1
<#
.SYNOPSIS
One window with deliberate layout faults, for Test-WindowAuditLayout.ps1 (ticket CYRFLP-0231). Run it with Windows
PowerShell 5.1: a WinForms window of that host is not DPI-aware, so on a scaled display Windows stretches it - which
the audit has to cope with too.

.DESCRIPTION
Faults on purpose: cut captions (button, label, checkbox, combo box value), two overlapping buttons, a button past its
group and one past the window, a picture button and (WPF) an edit box and a combo box without a name, pale text.
Beside each stands a control that is right, so that a finding too many shows as well.
#>
param(
    [ValidateSet('winforms', 'wpf')] [string]$Kind = 'winforms',
    [string]$Title = "CyrFlip audit fixture $Kind",
    [int]$Seconds = 60
)
$ErrorActionPreference = 'Stop'

if ($Kind -eq 'winforms') {
    Add-Type -AssemblyName System.Windows.Forms, System.Drawing
    [Windows.Forms.Application]::EnableVisualStyles()
    $form = [Windows.Forms.Form]::new()
    $form.Text = $Title
    $form.StartPosition = 'Manual'
    $form.Location = [Drawing.Point]::new(60, 60)
    $form.ClientSize = [Drawing.Size]::new(520, 420)
    $form.Font = [Drawing.Font]::new('Segoe UI', 9)

    function Add-Control($control, $x, $y, $width, $height, $text) {
        $control.Location = [Drawing.Point]::new($x, $y)
        $control.Size = [Drawing.Size]::new($width, $height)
        if ($null -ne $text) { $control.Text = $text }
        $form.Controls.Add($control)
        $control
    }

    $null = Add-Control ([Windows.Forms.Button]::new()) 20 20 52 26 'Assign shortcut'
    $null = Add-Control ([Windows.Forms.Button]::new()) 100 20 120 26 'Assign'
    $picture = Add-Control ([Windows.Forms.Button]::new()) 240 20 40 26 ''
    $square = [Drawing.Bitmap]::new(16, 16)
    $drawing = [Drawing.Graphics]::FromImage($square)
    $drawing.Clear([Drawing.Color]::Navy)
    $drawing.Dispose()
    $picture.Image = $square
    (Add-Control ([Windows.Forms.Label]::new()) 20 60 70 18 'Ctrl+Shift+F12').AutoSize = $false
    $null = Add-Control ([Windows.Forms.Label]::new()) 110 60 130 18 'Ctrl+Shift+F12'
    $null = Add-Control ([Windows.Forms.CheckBox]::new()) 260 58 80 22 'Remember the layout'
    $null = Add-Control ([Windows.Forms.CheckBox]::new()) 20 90 200 22 'Remember the layout'
    $null = Add-Control ([Windows.Forms.Button]::new()) 20 130 100 26 'Overlap one'
    $null = Add-Control ([Windows.Forms.Button]::new()) 100 142 100 26 'Overlap two'
    $pale = Add-Control ([Windows.Forms.Label]::new()) 20 190 200 18 'Pale text on white'
    $pale.ForeColor = [Drawing.Color]::FromArgb(190, 190, 190)
    $pale.BackColor = [Drawing.Color]::White
    (Add-Control ([Windows.Forms.Label]::new()) 240 190 200 18 'Dark text on white').BackColor = [Drawing.Color]::White
    $null = Add-Control ([Windows.Forms.TextBox]::new()) 20 220 160 23 $null
    $null = Add-Control ([Windows.Forms.Label]::new()) 200 220 60 18 'Search'
    $null = Add-Control ([Windows.Forms.TextBox]::new()) 270 220 160 23 $null
    $group = Add-Control ([Windows.Forms.GroupBox]::new()) 20 260 220 70 'Group'
    $inside = [Windows.Forms.Button]::new()
    $inside.Location = [Drawing.Point]::new(150, 20)
    $inside.Size = [Drawing.Size]::new(120, 26)
    $inside.Text = 'Sticks out'
    $group.Controls.Add($inside)
    $combo = Add-Control ([Windows.Forms.ComboBox]::new()) 260 270 80 23 $null
    $combo.DropDownStyle = 'DropDownList'
    $null = $combo.Items.Add('A very long selected value')
    $combo.SelectedIndex = 0
    $null = Add-Control ([Windows.Forms.Button]::new()) 480 370 80 26 'Outside window'

    $timer = [Windows.Forms.Timer]::new()
    $timer.Interval = $Seconds * 1000
    $timer.add_Tick({ $form.Close() })
    $timer.Start()
    # A process started hidden hands SW_HIDE to its first ShowWindow: spend it before the real show.
    $form.Show()
    $form.Hide()
    [Windows.Forms.Application]::Run($form)
    exit 0
}

Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase
[xml]$xaml = @"
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Title="$Title" Width="540" Height="460" Left="620" Top="60" ShowActivated="False" FontFamily="Segoe UI" FontSize="12">
  <Canvas>
    <Button Canvas.Left="20" Canvas.Top="20" Width="52" Height="26" Content="Assign shortcut"/>
    <Button Canvas.Left="100" Canvas.Top="20" Width="120" Height="26" Content="Assign"/>
    <Button Canvas.Left="240" Canvas.Top="20" Width="40" Height="26"><Rectangle Width="16" Height="16" Fill="Navy"/></Button>
    <StackPanel Canvas.Left="20" Canvas.Top="60" Width="70"><TextBlock Text="Ctrl+Shift+F12"/></StackPanel>
    <StackPanel Canvas.Left="110" Canvas.Top="60" Width="130"><TextBlock Text="Ctrl+Shift+F12"/></StackPanel>
    <CheckBox Canvas.Left="260" Canvas.Top="58" Width="80" Content="Remember the layout"/>
    <CheckBox Canvas.Left="20" Canvas.Top="90" Width="200" Content="Remember the layout"/>
    <Button Canvas.Left="20" Canvas.Top="130" Width="100" Height="26" Content="Overlap one"/>
    <Button Canvas.Left="100" Canvas.Top="142" Width="100" Height="26" Content="Overlap two"/>
    <Border Canvas.Left="20" Canvas.Top="190" Width="200" Height="18" Background="White"><TextBlock Foreground="#BEBEBE" Text="Pale text on white"/></Border>
    <Border Canvas.Left="240" Canvas.Top="190" Width="200" Height="18" Background="White"><TextBlock Foreground="#202020" Text="Dark text on white"/></Border>
    <TextBox Canvas.Left="20" Canvas.Top="220" Width="160"/>
    <Label Canvas.Left="200" Canvas.Top="217" Content="Search" Name="SearchLabel"/>
    <TextBox Canvas.Left="270" Canvas.Top="220" Width="160" AutomationProperties.LabeledBy="{Binding ElementName=SearchLabel}"/>
    <GroupBox Canvas.Left="20" Canvas.Top="260" Width="220" Height="70" Header="Group">
      <Canvas><Button Canvas.Left="150" Canvas.Top="10" Width="120" Height="26" Content="Sticks out"/></Canvas>
    </GroupBox>
    <ComboBox Canvas.Left="260" Canvas.Top="270" Width="80" SelectedIndex="0"><ComboBoxItem>A very long selected value</ComboBoxItem></ComboBox>
    <Button Canvas.Left="480" Canvas.Top="370" Width="80" Height="26" Content="Outside window"/>
    <TextBlock Canvas.Left="20" Canvas.Top="350" Width="90" Text="Trimmed on purpose here" TextTrimming="CharacterEllipsis"/>
    <TextBlock Canvas.Left="140" Canvas.Top="350" Width="300" Text="Wide stretched label with short text"/>
  </Canvas>
</Window>
"@
$window = [Windows.Markup.XamlReader]::Load([System.Xml.XmlNodeReader]::new($xaml))
$timer = [Windows.Threading.DispatcherTimer]::new()
$timer.Interval = [TimeSpan]::FromSeconds($Seconds)
$timer.add_Tick({ $window.Close() })
$timer.Start()
$null = $window.ShowDialog()
exit 0

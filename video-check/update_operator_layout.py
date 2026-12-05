from pathlib import Path

root = Path(__file__).resolve().parents[1]
path = root / 'MainWindow.xaml'
text = path.read_text(encoding='utf-8-sig')
text = text.replace('xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"', 'xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"\n        xmlns:local="clr-namespace:H08Multispectral"', 1)
needle = '                <ToggleButton x:Name="ImageStorageTabButton"'
text = text.replace(needle, '''                <ToggleButton x:Name="ReviewTabButton" Content="Ảnh chụp" Tag="Review" MinWidth="100" Style="{StaticResource TabButtonStyle}" Click="TabButton_Click" />
''' + needle, 1)
start = text.index('                    <Grid Margin="0,0,0,12">', text.index('<Border x:Name="LiveCameraPanel"'))
end = text.index('                <Grid Grid.Row="1">', start)
text = text[:start] + '''                    <Grid Margin="0,0,0,8">
                        <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
                        <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                        <StackPanel><TextBlock x:Name="LiveCameraTitleText" Text="Camera trực tiếp" Style="{StaticResource SectionTitle}" Margin="0,0,0,2"/><TextBlock x:Name="LiveCameraSubtitleText" Visibility="Collapsed"/></StackPanel>
                        <TextBlock x:Name="OperatorReadinessText" Grid.Column="1" Text="Đang chuẩn bị" Foreground="{StaticResource WarningBrush}" VerticalAlignment="Center" Margin="8,0,0,0" AutomationProperties.LiveSetting="Polite"/>
                        <Grid Grid.Row="1" Grid.ColumnSpan="2" Margin="0,8,0,0">
                            <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                            <TextBlock Text="Cấu hình" VerticalAlignment="Center" Margin="0,0,8,0"/>
                            <ComboBox x:Name="QuickProfileComboBox" Grid.Column="1" MinHeight="44" SelectionChanged="QuickProfileComboBox_SelectionChanged" AutomationProperties.Name="Cấu hình chụp nhanh"/>
                            <Button x:Name="ApplyQuickProfileButton" Grid.Column="2" Content="Áp dụng" MinHeight="44" Padding="12,4" Margin="8,0,0,0" Click="ApplyQuickProfileButton_Click"/>
                        </Grid>
                    </Grid>
''' + text[end:]
text = text.replace('x:Name="CameraToolbar" Columns="5" Rows="2"', 'x:Name="CameraToolbar" Columns="4" Rows="1"', 1)
needle = '                                </UniformGrid>\n\n                                <Grid>'
start = text.index('<UniformGrid x:Name="CameraToolbar"')
end = text.index(needle, start)
text = text[:end] + '''                                    <Button x:Name="ReviewLatestButton" Content="Xem lại" Tag="REVIEW" Style="{StaticResource ToolbarButtonStyle}" Click="ReviewLatestButton_Click" ToolTip="Xem ảnh mới nhất và so sánh ảnh"/>
''' + text[end:]
needle = '                        <Image x:Name="LiveVideoImage"'
start = text.index(needle)
end = text.index('/>', start) + 2
text = text[:end] + '''
                        <Button x:Name="LastCaptureButton" Grid.Row="0" Visibility="Collapsed" HorizontalAlignment="Left" VerticalAlignment="Bottom" Margin="10" Padding="6" Background="#E6111827" BorderBrush="#64748B" Click="ReviewLatestButton_Click" AutomationProperties.Name="Xem ảnh vừa lưu">
                            <StackPanel Orientation="Horizontal"><Image x:Name="LastCaptureImage" Width="64" Height="40" Stretch="Uniform"/><TextBlock Text="Đã lưu ảnh&#x0a;Chạm để xem" Foreground="White" VerticalAlignment="Center" Margin="8,0,4,0"/></StackPanel>
                        </Button>
''' + text[end:]
start = text.index('            <ScrollViewer Grid.Column="2"')
text = text[:start] + '''            <Grid Grid.Column="2"><Grid.RowDefinitions><RowDefinition Height="*"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
''' + text[start:].replace('            <ScrollViewer Grid.Column="2"', '            <ScrollViewer Grid.Row="0"', 1)
end = text.index('        <ScrollViewer x:Name="CameraSettingsTabContent"')
region = text[:end]
close = region.rfind('            </ScrollViewer>') + len('            </ScrollViewer>')
text = text[:close] + '''
                <Button x:Name="PinnedAllOffButton" Grid.Row="1" Content="Tắt tất cả đèn" MinHeight="48" Style="{StaticResource DangerButtonStyle}" Margin="0,6,0,0" Click="AllOffButton_Click" ToolTip="Tắt toàn bộ kênh đèn. Nút này luôn nằm ngoài vùng cuộn."/>
            </Grid>
''' + text[close:]
text = text.replace('<Button Grid.Column="2"\n                                        Content="ALL OFF"', '<Button Visibility="Collapsed" Grid.Column="2"\n                                        Content="ALL OFF"', 1)
text = text.replace('Text="Selected:"', 'Text="Đã chọn:"', 1).replace('Text="Active:"', 'Text="Đang bật:"', 1)
needle = '                            <StackPanel x:Name="LightChipGrid"'
text = text.replace(needle, '                            <TextBlock x:Name="LightStateBanner" Text="Chưa bật đèn" TextWrapping="Wrap" FontSize="14" FontWeight="SemiBold" Margin="0,0,0,10" AutomationProperties.LiveSetting="Polite"/>\n' + needle, 1)
text = text.replace('Width="104"\n                                              Height="34"', 'Width="160"\n                                              Height="48"', 1)
text = text.replace('x:Name="MotorToggleButton"\n                                    Content="MOTOR ON"', 'x:Name="MotorToggleButton"\n                                    Content="Bật motor"', 1)
text = text.replace('Click="MotorToggleButton_Click"\n                                    Height="34"', 'Click="MotorToggleButton_Click"\n                                    Height="48"', 1)
needle = '        <ScrollViewer x:Name="CameraSettingsTabContent"'
text = text.replace(needle, '''        <Grid x:Name="ReviewTabContent" Grid.Row="2" Visibility="Collapsed"><local:ImageReviewControl x:Name="ReviewImages"/></Grid>

''' + needle, 1)
path.write_text(text, encoding='utf-8', newline='\r\n')
print('Operator layout updated.')

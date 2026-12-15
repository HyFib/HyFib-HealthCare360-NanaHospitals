// The windows the staff app is drawn in at Nana Hospitals: HC360 Desktop (WebView2) on Windows, maximised on each screen
// the SRS allows (1366x768 minimum, 1920x1080 recommended, docs/requirements/SRS.md) and the others a hospital PC has,
// at Windows' display scaling, and the narrowest the Desktop window can be made (MainWindow.xaml, MinWidth 960).
// On a small screen at 125% or 150% scaling the screen is narrower than that minimum, and the Desktop window lowers its
// minimum to the screen (WindowFit.cs), so those screens are drawn here too: down to 683 px wide at 1024x768 and 150%.
//
// A window's inside is its screen in CSS pixels (the screen's pixels divided by the scaling), less the taskbar (48 px)
// and the window's title bar (32 px) in height. The width is what lays a screen out; the height decides little more than
// where the page scrolls.

export interface AppWindow {
  /** As a person would name it: the screen and its scaling. */
  name: string;
  width: number;
  height: number;
}

const maximised = (name: string, width: number, height: number): AppWindow => ({ name, width, height: height - 80 });

export const WINDOWS: readonly AppWindow[] = [
  // MinWidth 960 and MinHeight 600 are the window's outer size: 8 px of border on each side, and the title bar.
  { name: 'the narrowest HC360 Desktop window', width: 944, height: 560 },
  maximised('1024x768 at 150%', 683, 512),
  maximised('1024x768 at 125%', 819, 614),
  maximised('1280x720 at 150%', 853, 480),
  maximised('1366x768 at 150%', 911, 512),
  maximised('1024x768', 1024, 768),
  maximised('1366x768 at 125%', 1093, 614),
  maximised('1280x720, or 1920x1080 at 150%', 1280, 720),
  maximised('1366x768', 1366, 768),
  maximised('1440x900', 1440, 900),
  maximised('1920x1080 at 125%', 1536, 864),
  maximised('1600x900', 1600, 900),
  maximised('1920x1080', 1920, 1080),
];

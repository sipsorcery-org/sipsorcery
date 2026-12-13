//-----------------------------------------------------------------------------
// Filename: BrowserFactory.cs
//
// Description: Starts the browser the interop tests run against, through WebDriver.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 12 Dec 2026	Aaron Clauson	Created, Dublin, Ireland.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;
using OpenQA.Selenium.Chromium;
using OpenQA.Selenium.Edge;
using OpenQA.Selenium.Firefox;
using OpenQA.Selenium.Safari;

namespace SIPSorcery.BrowserTests
{
    public enum BrowserKind
    {
        Chrome,
        Edge,
        Firefox,
        Safari
    }

    /// <summary>
    /// Starts the browser named by SIPSORCERY_BROWSER (chrome, the default, edge, firefox or safari).
    /// Chrome, Edge and Firefox run headless unless SIPSORCERY_BROWSER_HEADLESS is 0. Safari has no
    /// headless mode: it needs a desktop session and remote automation turned on once with
    /// "safaridriver --enable" (sudo on a CI runner). Selenium Manager finds or fetches the driver.
    /// </summary>
    /// <remarks>
    /// Each browser keeps its default WebRTC behaviour (host candidates hidden behind mDNS names,
    /// for one), since that's what SIPSorcery meets in the field. The only changes are the ones a
    /// test page with no person in front of it needs: audio without a user gesture, and no
    /// throttling of a page that isn't visible. Firefox also gets fake devices with no permission
    /// prompt, so the page can hold a microphone: without one, Firefox gathers candidates only on
    /// the interface of its default route, which it couldn't find on GitHub's Ubuntu runner.
    /// </remarks>
    public static class BrowserFactory
    {
        public const string BROWSER_ENV = "SIPSORCERY_BROWSER";
        public const string HEADLESS_ENV = "SIPSORCERY_BROWSER_HEADLESS";
        public const string ARGS_ENV = "SIPSORCERY_BROWSER_ARGS";
        public const string PER_TEST_ENV = "SIPSORCERY_BROWSER_PER_TEST";

        public static BrowserKind FromEnvironment()
        {
            string? name = Environment.GetEnvironmentVariable(BROWSER_ENV);
            if (string.IsNullOrWhiteSpace(name))
            {
                return BrowserKind.Chrome;
            }

            return name.Trim().ToLowerInvariant() switch
            {
                "chrome" => BrowserKind.Chrome,
                "edge" or "msedge" => BrowserKind.Edge,
                "firefox" => BrowserKind.Firefox,
                "safari" => BrowserKind.Safari,
                _ => throw new ArgumentException($"{BROWSER_ENV} is \"{name}\": it must be chrome, edge, firefox or safari.")
            };
        }

        private static bool Headless => Environment.GetEnvironmentVariable(HEADLESS_ENV) != "0";

        public static IWebDriver Create(BrowserKind kind)
        {
            switch (kind)
            {
                case BrowserKind.Chrome:
                    var chrome = new ChromeOptions();
                    AddChromiumArguments(chrome);
                    return new ChromeDriver(chrome);

                case BrowserKind.Edge:
                    var edge = new EdgeOptions();
                    AddChromiumArguments(edge);
                    return new EdgeDriver(edge);

                case BrowserKind.Firefox:
                    var firefox = new FirefoxOptions();
                    if (Headless)
                    {
                        firefox.AddArgument("-headless");
                    }
                    // 0 is "allow": audio starts without a user gesture.
                    firefox.SetPreference("media.autoplay.default", 0);
                    firefox.SetPreference("media.autoplay.block-webaudio", false);
                    // For the microphone the page holds (BrowserPeer.HoldMicrophone).
                    firefox.SetPreference("media.navigator.streams.fake", true);
                    firefox.SetPreference("media.navigator.permission.disabled", true);
                    // Fake devices don't count as capturing without this.
                    firefox.SetPreference("media.navigator.permission.fake", true);
                    AddExtraArguments(firefox.AddArgument);
                    return new FirefoxDriver(firefox);

                case BrowserKind.Safari:
                    return new SafariDriver(new SafariOptions());

                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }

        private static void AddChromiumArguments(ChromiumOptions options)
        {
            if (Headless)
            {
                options.AddArgument("--headless=new");
            }
            options.AddArgument("--autoplay-policy=no-user-gesture-required");
            options.AddArgument("--no-first-run");
            options.AddArgument("--no-default-browser-check");
            options.AddArgument("--disable-background-timer-throttling");
            options.AddArgument("--disable-renderer-backgrounding");
            options.AddArgument("--disable-backgrounding-occluded-windows");
            AddExtraArguments(options.AddArgument);
        }

        private static void AddExtraArguments(Action<string> add)
        {
            string? extra = Environment.GetEnvironmentVariable(ARGS_ENV);
            if (!string.IsNullOrWhiteSpace(extra))
            {
                foreach (string arg in extra.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    add(arg);
                }
            }
        }
    }
}

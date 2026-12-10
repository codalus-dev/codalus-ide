# The Homebrew cask of the nightly build (filled in by eng/update-homebrew-tap.sh and pushed to codalus-dev/homebrew-tap):
# `brew install --cask codalus-dev/tap/codalus@nightly`. The same app as the stable cask (the two conflict), from the
# latest nightly prerelease's .app.zip; `brew upgrade` moves it to the next nightly.
cask "codalus@nightly" do
  arch arm: "arm64", intel: "x64"

  version "{{VERSION}}"
  sha256 arm:   "{{SHA256_ARM64}}",
         intel: "{{SHA256_X64}}"

  url "https://github.com/codalus-dev/codalus-ide/releases/download/v#{version}/codalus-#{version}-osx-#{arch}.app.zip",
      verified: "github.com/codalus-dev/codalus-ide/"
  name "Codalus IDE Nightly"
  desc "Cross-platform, open-source IDE for .NET (nightly build)"
  homepage "https://codalus.dev/"

  # Nightlies are prereleases, which the default strategy skips.
  livecheck do
    url :url
    regex(/^v?(\d+(?:\.\d+)+-nightly\.\d+\.\d+)$/i)
    strategy :github_releases do |json, regex|
      json.map do |release|
        next if release["draft"]

        match = release["tag_name"]&.match(regex)
        next if match.blank?

        match[1]
      end
    end
  end

  conflicts_with cask: "codalus"
  depends_on macos: ">= :sequoia"

  app "Codalus IDE.app"
  binary "#{appdir}/Codalus IDE.app/Contents/MacOS/codalus"

  zap trash: [
    "~/Library/Application Support/Codalus",
    "~/Library/Caches/Codalus",
    "~/Library/Caches/velopack/Codalus",
    "~/Library/Logs/Codalus",
    "~/Library/Preferences/io.github.stavroskasidis.codalus.plist",
    "~/Library/Saved Application State/io.github.stavroskasidis.codalus.savedState",
  ]
end

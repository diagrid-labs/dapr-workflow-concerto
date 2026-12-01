set -euo pipefail

# Install exactly the Aspire CLI the demo is built for (13.x packages, so not the 17.x CLI).
curl -fsSL https://aka.ms/aspire/get/install.sh | bash -s -- --version 13.6.5
echo 'export PATH="$HOME/.aspire/bin:$PATH"' >> ~/.bashrc
export PATH="$HOME/.aspire/bin:$PATH"
dapr uninstall || true
dapr init --runtime-version 1.19.2

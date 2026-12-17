FROM python:3.12-slim AS base

WORKDIR /app

# smartthings-local brings its own pure-Python DTLS engine but still links
# pyOpenSSL/cryptography; the slim image has the runtime, pip pulls the wheels.
COPY Services/Conectify.Services.SmartThings.Bridge/requirements.txt ./
RUN pip install --no-cache-dir -r requirements.txt

COPY Services/Conectify.Services.SmartThings.Bridge/smartthings_bridge ./smartthings_bridge

# The client certificate (minted once, see README) is mounted read-only here.
VOLUME ["/config"]
# The appliance list the user adds in the UI is persisted here - keep it writable.
VOLUME ["/data"]

# UDP out to each appliance's OCF port; serves HTTP in on HTTP_PORT (default 8080).
ENTRYPOINT ["python", "-m", "smartthings_bridge"]

"""One HTTPS GET of /healthz and one of /readyz. No retries and no proxy."""

import json
import ssl
import urllib.error
import urllib.request
from dataclasses import dataclass
from http.client import HTTPException
from urllib.parse import urlsplit

_USER_AGENT = "pencil2-external-monitor"
_BODY_LIMIT = 8192
_NETWORK = (OSError, HTTPException)


class RedirectRefused(Exception):
    """The probe or webhook refused to follow a redirect."""


class RejectRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        # Argument ceiling overridden: HTTPRedirectHandler.redirect_request defines this signature.
        raise RedirectRefused()


class DirectOnly(urllib.request.ProxyHandler):
    """Ignore proxy environment variables so the webhook URL is not disclosed to a proxy."""

    def __init__(self):
        super().__init__({})


@dataclass(frozen=True)
class EndpointProbe:
    name: str
    reason: str | None


def build_opener() -> urllib.request.OpenerDirector:
    context = ssl.create_default_context()
    return urllib.request.build_opener(
        DirectOnly(),
        RejectRedirect(),
        urllib.request.HTTPSHandler(context=context),
    )


def probe_pair(origin: str, timeout: float, opener) -> tuple[EndpointProbe, EndpointProbe]:
    return (
        probe_endpoint(f"{origin}/healthz", "healthz", timeout, opener),
        probe_endpoint(f"{origin}/readyz", "readyz", timeout, opener),
    )


def probe_endpoint(url: str, name: str, timeout: float, opener) -> EndpointProbe:
    if urlsplit(url).scheme != "https":
        return EndpointProbe(name, "unreachable")
    try:
        code, body = _get(url, timeout, opener)
    except RedirectRefused:
        return EndpointProbe(name, "unreachable")
    except urllib.error.HTTPError as error:
        return EndpointProbe(name, classify(error.code, _error_body(error)))
    except _NETWORK:
        return EndpointProbe(name, "unreachable")
    return EndpointProbe(name, classify(code, body))


def classify(code: int, body: bytes) -> str | None:
    status = _status_name(body)
    if code == 200 and status == "ok":
        return None
    if status is not None and status != "ok":
        return "not-ok"
    if code != 200:
        return "http-status"
    return "invalid-body"


def _get(url: str, timeout: float, opener) -> tuple[int, bytes]:
    request = urllib.request.Request(url, method="GET", headers=_headers())
    with opener.open(request, timeout=timeout) as response:
        return response.status, _read_limited(response)


def _headers() -> dict[str, str]:
    return {"Accept": "application/json", "User-Agent": _USER_AGENT}


def _read_limited(response) -> bytes:
    return response.read(_BODY_LIMIT)


def _error_body(error: urllib.error.HTTPError) -> bytes:
    try:
        return error.read(_BODY_LIMIT)
    except _NETWORK:
        return b""


def _status_name(body: bytes) -> str | None:
    try:
        document = json.loads(body.decode("utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError):
        return None
    if not isinstance(document, dict):
        return None
    status = document.get("status")
    if not isinstance(status, str):
        return None
    return status

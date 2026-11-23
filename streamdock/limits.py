from collections import Counter
from contextlib import contextmanager
from dataclasses import dataclass, field
from threading import Condition
from time import monotonic
from urllib.parse import urlsplit

from .folders import validated_folders


@dataclass(frozen=True)
class Settings:
    active: int = 2
    workers: int = 6
    per_host: int = 6
    speed_kib: int = 0
    category_folders: dict[str, str] = field(default_factory=dict)

    def __post_init__(self):
        for value, minimum, maximum, label in (
            (self.active, 1, 8, "Active downloads"),
            (self.workers, 1, 16, "Connections per download"),
            (self.per_host, 1, 32, "Connections per host"),
            (self.speed_kib, 0, 1048576, "Speed limit"),
        ):
            if type(value) is not int or not minimum <= value <= maximum:
                raise ValueError(f"{label} must be between {minimum} and {maximum}.")
        object.__setattr__(self, "category_folders", validated_folders(self.category_folders))


class Stopped(Exception):
    pass


class TransferLimits:
    def __init__(self, settings):
        self._condition = Condition()
        self._hosts = Counter()
        self._settings = settings
        self._rate = settings.speed_kib * 1024
        self._tokens = 0.0
        self._updated = monotonic()

    @staticmethod
    def _check(events):
        if any(event is not None and event.is_set() for event in events):
            raise Stopped()

    def configure(self, settings):
        with self._condition:
            rate = settings.speed_kib * 1024
            if self._rate != rate:
                self._rate = rate
                self._tokens = 0.0
                self._updated = monotonic()
            self._settings = settings
            self._condition.notify_all()

    def connections(self):
        with self._condition:
            return dict(self._hosts)

    @contextmanager
    def connection(self, url, events):
        host = urlsplit(url).hostname
        with self._condition:
            while self._hosts[host] >= self._settings.per_host:
                self._check(events)
                self._condition.wait(0.1)
            self._check(events)
            self._hosts[host] += 1
        try:
            yield
        finally:
            with self._condition:
                self._hosts[host] -= 1
                if not self._hosts[host]:
                    del self._hosts[host]
                self._condition.notify_all()

    def allowance(self, maximum, events):
        with self._condition:
            while self._rate:
                self._check(events)
                now = monotonic()
                capacity = max(1, self._rate // 10)
                self._tokens = min(capacity, self._tokens + (now - self._updated) * self._rate)
                self._updated = now
                batch = min(capacity, maximum, 16 * 1024)
                if self._tokens >= batch:
                    count = min(maximum, int(self._tokens))
                    self._tokens -= count
                    return count, self._rate
                self._condition.wait(min(0.1, (batch - self._tokens) / self._rate))
            return maximum, 0

    def refund(self, count, rate):
        if not rate or not count:
            return
        with self._condition:
            if rate == self._rate:
                self._tokens = min(max(1, rate // 10), self._tokens + count)
                self._condition.notify_all()

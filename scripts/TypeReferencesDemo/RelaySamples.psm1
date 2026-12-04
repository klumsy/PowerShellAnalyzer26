enum PsaRelayState {
    Ready
    Reviewing
}

class PsaRelayBase {
    [string] $Station
}

class PsaRelaySample : PsaRelayBase {
    [PsaRelayState] $State = [PsaRelayState]::Ready

    PsaRelaySample([string] $station) {
        $this.Station = $station
    }

    [string] Report([int] $count) {
        return "$($this.Station): $count readings"
    }

    [string] Report([string] $label) {
        return "$($this.Station): $label"
    }
}

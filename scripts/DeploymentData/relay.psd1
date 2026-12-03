@{
    Deployment = @{
        'Relay Station' = 'Alder North'
        Region = 'Coastal'
        Targets = @(
            @{ Name = 'Alder'; Endpoint = 'alder.example.net'; Weight = 65 }
            @{ Name = 'Harbor'; Endpoint = 'harbor.example.net'; Weight = 35 }
        )
    }
}

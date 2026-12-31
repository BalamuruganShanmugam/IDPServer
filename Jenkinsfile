#!groovy

node('FileFormat')
{
    timestamps
    {
        timeout(time: 7200000, unit: 'MILLISECONDS')
        {
            stage 'Checkout'
            try
            {
                checkout scm
            }
            catch(Exception e)
            {
                currentBuild.result = 'FAILURE'
            }

            if(currentBuild.result != 'FAILURE')
            {
                stage 'Build Source'
                try
                {
                    gitlabCommitStatus("Build")
                    {
                        bat 'powershell.exe -ExecutionPolicy ByPass -File build/build.ps1 -Script ' + env.WORKSPACE + '/build/build.cake -Target Build'
                    }
                }
                catch(Exception e)
                {
                    currentBuild.result = 'FAILURE'
                }
            }

            if(currentBuild.result != 'FAILURE')
            {
                stage 'Test'
                try
                {
                    if(!env.BOLDIDP_TEST_POSTGRES)
                    {
                        echo 'WARNING: BOLDIDP_TEST_POSTGRES is not set, so the PostgreSQL tests are skipped.'
                    }
                    gitlabCommitStatus("Test")
                    {
                        bat 'dotnet test BoldIdp.Server.sln --configuration Release --nologo'
                    }
                }
                catch(Exception e)
                {
                    echo "Tests failed: " + e.toString()
                    currentBuild.result = 'FAILURE'
                }
            }

            stage 'Delete Workspace'
            try
            {
                step([$class: 'WsCleanup'])
            }
            catch(Exception e)
            {
                echo "Cleanup failed: " + e.toString()
            }
        }
    }
}

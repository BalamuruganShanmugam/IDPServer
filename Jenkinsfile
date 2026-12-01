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

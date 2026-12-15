using Amazon.Lambda.Core;
using Newtonsoft.Json;
using Org.BouncyCastle.Asn1.Ocsp;
using ScanPay.DataModel.Model;
using ScanPay.Subscription.Model;
using ScanPay.Utility.Model;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

// Assembly attribute to enable the Lambda function's JSON input to be converted into a .NET class.
[assembly: LambdaSerializer(typeof(Amazon.Lambda.Serialization.Json.JsonSerializer))]

namespace ScanPay.Lambda.ProcessSubscriptionActivity
{
    public class Function : BaseLambdaClient
    {
        private const string OperationName = "ProcessSubscriptionActivity::FunctionHandler";

        public async Task<LambdaResponse> FunctionHandler(SubscriptionActivity activity, ILambdaContext context)
        {
            return await ExecApiAsync(
                context: context,
                correlationID: FormatValue.NewID(),
                request: null,
                operation: OperationName,
                action: async () =>
                {
                    Logger.Info($"activity - {JsonConvert.SerializeObject(activity)}", context);
                    await SubscriptionOperation.UpdateSubscriptionActivityAsync(activity.AccountID, activity, context);
                    return LambdaResponseFactory.Success<LambdaResponse>();
                },
                accountID: "",
                serviceName: "SubscriptionAPI",
                dataFactory: () => new Dictionary<string, string>
                {
                    ["component"] = "ProcessSubscriptionActivity",
                    ["lambda_request_id"] = context?.AwsRequestId ?? "",
                    ["operation"] = OperationName,
                });
        }
    }
}
